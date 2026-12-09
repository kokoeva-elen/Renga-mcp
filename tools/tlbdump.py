#!/usr/bin/env python3
"""
Minimal reader for MSFT-format COM type libraries (.tlb or TYPELIB resource).

Purpose: produce a verifiable, plain-text/JSON dump of the Renga COM API
(interfaces, methods, properties, parameters, enums, records, coclasses)
directly from the type library shipped inside the installed RengaCOMAPI.dll.

Layout follows the publicly documented MSFT structures used by Wine
(dlls/oleaut32/typelib.h). Only read access, no code execution.

Usage:
    python3 -I tlbdump.py <file.tlb|file.dll> <out.json> [out.txt]
"""
import json
import struct
import sys
import uuid

VT_NAMES = {
    0: "VT_EMPTY", 1: "VT_NULL", 2: "short", 3: "int", 4: "float", 5: "double",
    6: "CURRENCY", 7: "DATE", 8: "BSTR", 9: "IDispatch*", 10: "SCODE",
    11: "VARIANT_BOOL", 12: "VARIANT", 13: "IUnknown*", 14: "DECIMAL",
    16: "char", 17: "unsigned char", 18: "unsigned short", 19: "unsigned int",
    20: "int64", 21: "uint64", 22: "int", 23: "unsigned int", 24: "void",
    25: "HRESULT", 26: "PTR", 27: "SAFEARRAY", 28: "CARRAY", 29: "USERDEFINED",
    30: "LPSTR", 31: "LPWSTR", 36: "RECORD", 37: "INT_PTR", 38: "UINT_PTR",
    64: "FILETIME", 72: "CLSID",
}
TKIND = {0: "enum", 1: "record", 2: "module", 3: "interface", 4: "dispatch",
         5: "coclass", 6: "alias", 7: "union"}
INVOKEKIND = {1: "func", 2: "propget", 4: "propput", 8: "propputref"}
PARAMFLAGS = {0x1: "in", 0x2: "out", 0x4: "lcid", 0x8: "retval", 0x10: "optional",
              0x20: "hasdefault", 0x40: "hascustdata"}
TYPEFLAGS = {0x1: "appobject", 0x2: "cancreate", 0x4: "licensed", 0x8: "predeclid",
             0x10: "hidden", 0x20: "control", 0x40: "dual", 0x80: "nonextensible",
             0x100: "oleautomation", 0x200: "restricted", 0x400: "aggregatable",
             0x800: "replaceable", 0x1000: "dispatchable", 0x2000: "reversebind",
             0x4000: "proxy"}
KNOWN_GUIDS = {
    "00000000-0000-0000-c000-000000000046": "IUnknown",
    "00020400-0000-0000-c000-000000000046": "IDispatch",
    "00020430-0000-0000-c000-000000000046": "stdole",
}

# Type indexes inside stdole2.tlb (OLE Automation library, LIBID 00020430-...).
# Index values are taken from stdole2.tlb as shipped with Windows; they are only
# used to print readable names in the dump.
STDOLE2_INDEX = {
    ("stdole2.tlb", 0): "GUID",
    ("stdole2.tlb", 1): "DISPPARAMS",
    ("stdole2.tlb", 2): "EXCEPINFO",
    ("stdole2.tlb", 3): "IUnknown",
    ("stdole2.tlb", 4): "IDispatch",
}

SEG_NAMES = ["TypeInfoTab", "ImpInfo", "ImpFiles", "RefTab", "GuidHashTab", "GuidTab",
             "NameHashTab", "NameTab", "StringTab", "TypdescTab", "ArrayDescriptions",
             "CustData", "CDGuids", "res0e", "res0f"]


def load_tlb_bytes(path):
    data = open(path, "rb").read()
    if data[:4] == b"MSFT":
        return data
    # PE file: locate TYPELIB resource without external deps if pefile missing
    import pefile  # noqa: WPS433 (only needed for DLL input)
    pe = pefile.PE(data=data)
    for e in pe.DIRECTORY_ENTRY_RESOURCE.entries:
        if e.name is not None and str(e.name) == "TYPELIB":
            d = e.directory.entries[0].directory.entries[0].data.struct
            return pe.get_data(d.OffsetToData, d.Size)
    raise SystemExit("TYPELIB resource not found")


class Tlb:
    def __init__(self, data):
        self.d = data
        hdr = struct.unpack_from("<21i", data, 0)
        (self.magic1, self.magic2, self.posguid, self.lcid, self.lcid2, self.varflags,
         self.version, self.flags, self.nrtypeinfos, self.helpstring, self.helpstringcontext,
         self.helpcontext, self.nametablecount, self.nametablechars, self.NameOffset,
         self.helpfile, self.CustomDataOffset, self.res44, self.res48, self.dispatchpos,
         self.nimpinfos) = hdr
        off = 21 * 4
        if self.varflags & 0x100:
            off += 4  # helpstringdll
        self.typeinfo_offsets = struct.unpack_from("<%di" % self.nrtypeinfos, data, off)
        off += 4 * self.nrtypeinfos
        self.seg = {}
        for i, name in enumerate(SEG_NAMES):
            o, length, _, _ = struct.unpack_from("<4i", data, off + i * 16)
            self.seg[name] = (o, length)
        self._load_typedescs()

    # ---- primitive readers -------------------------------------------------
    def i32(self, off):
        return struct.unpack_from("<i", self.d, off)[0]

    def name(self, offset):
        if offset < 0:
            return None
        base = self.seg["NameTab"][0]
        _href, _next, namelen = struct.unpack_from("<3i", self.d, base + offset)
        n = namelen & 0xFF
        return self.d[base + offset + 12: base + offset + 12 + n].decode("latin-1")

    def string(self, offset):
        if offset < 0:
            return None
        base = self.seg["StringTab"][0]
        n = struct.unpack_from("<h", self.d, base + offset)[0]
        raw = self.d[base + offset + 2: base + offset + 2 + n]
        try:
            return raw.decode("utf-8")
        except UnicodeDecodeError:
            return raw.decode("cp1251", errors="replace")

    def guid(self, offset):
        if offset < 0:
            return None
        base = self.seg["GuidTab"][0]
        return str(uuid.UUID(bytes_le=self.d[base + offset: base + offset + 16]))

    def _load_typedescs(self):
        o, length = self.seg["TypdescTab"]
        self.typedescs = []
        for i in range(max(length, 0) // 8):
            self.typedescs.append(struct.unpack_from("<4h", self.d, o + i * 8))

    # ---- type resolution ---------------------------------------------------
    def href_name(self, href):
        if href is None or href == -1:
            return None
        if href & 1 == 0 and href & 2 == 0:
            idx = href // 0x64
            if 0 <= idx < self.nrtypeinfos:
                return self.typeinfo_name(idx)
            return "href(0x%x)" % href
        # imported reference
        imp_off = href & ~3
        base = self.seg["ImpInfo"][0]
        flags, ofile, oguid = struct.unpack_from("<3i", self.d, base + imp_off)
        if flags & 0x10000:  # MSFT_IMPINFO_OFFSET_IS_GUID
            g = self.guid(oguid)
            return KNOWN_GUIDS.get(g, "imported{%s}" % g)
        lib = self.impfile_name(ofile)
        return STDOLE2_INDEX.get((lib.lower(), oguid), "%s#%d" % (lib, oguid))

    def impfile_name(self, ofile):
        base = self.seg["ImpFiles"][0] + ofile
        # MSFT_ImpFile: INT guid; LCID lcid; INT version; INT16 len(<<2|flags); char name[]
        n = struct.unpack_from("<h", self.d, base + 12)[0] >> 2
        return self.d[base + 14: base + 14 + n].decode("latin-1")

    def tdesc(self, t):
        if t < 0:
            vt = t & 0x0FFF
            return VT_NAMES.get(vt, "VT_%d" % vt)
        if t // 8 >= len(self.typedescs):
            return "tdesc(%d)" % t
        td = self.typedescs[t // 8]
        vt = td[0] & 0x0FFF
        if vt in (26, 27):  # PTR, SAFEARRAY
            inner = VT_NAMES.get(td[2] & 0x0FFF, "VT_%d" % td[2]) if td[3] < 0 else self.tdesc(td[2])
            return ("%s*" % inner) if vt == 26 else ("SAFEARRAY(%s)" % inner)
        if vt == 29:  # USERDEFINED
            href = (td[2] & 0xFFFF) | ((td[3] & 0xFFFF) << 16)
            if href & 0x80000000:
                href -= 1 << 32
            return self.href_name(href) or "userdefined"
        if vt == 28:
            return "CARRAY"
        return VT_NAMES.get(vt, "VT_%d" % vt)

    # ---- typeinfo ------------------------------------------------------------
    def typeinfo_base(self, idx):
        o = self.seg["TypeInfoTab"][0] + idx * 0x64
        f = struct.unpack_from("<19i2h5i", self.d, o)
        keys = ["typekind", "memoffset", "res2", "res3", "res4", "res5", "cElement", "res7",
                "res8", "res9", "resA", "posguid", "flags", "NameOffset", "version",
                "docstringoffs", "helpstringcontext", "helpcontext", "oCustData",
                "cImplTypes", "cbSizeVft", "size", "datatype1", "datatype2", "res18", "res19"]
        return dict(zip(keys, f))

    def typeinfo_name(self, idx):
        return self.name(self.typeinfo_base(idx)["NameOffset"])

    def members(self, base):
        cfuncs = base["cElement"] & 0xFFFF
        cvars = (base["cElement"] >> 16) & 0xFFFF
        off = base["memoffset"]
        if cfuncs + cvars == 0 or off <= 0 or off >= len(self.d):
            return [], []
        infolen = self.i32(off)
        total = cfuncs + cvars
        memids = [self.i32(off + infolen + (i + 1) * 4) for i in range(total)]
        names = [self.i32(off + infolen + (total + i + 1) * 4) for i in range(total)]
        funcs, vars_ = [], []
        rec = off + 4
        for i in range(cfuncs):
            info = self.i32(rec)
            reclen = info & 0xFFFF
            datatype, flags, vtoff, _fdsize, fkccic, nrargs, nroargs = struct.unpack_from(
                "<iihhihh", self.d, rec + 4)
            invkind = (fkccic >> 3) & 0xF
            help_off = None
            if reclen >= 0x1C and (fkccic & 0x100) == 0:
                pass
            # optional fields: HelpContext(+0x18) oHelpString(+0x1C)
            opt_start = rec + 0x18
            nparams_bytes = nrargs * 12
            has_defaults = bool(fkccic & 0x1000)
            opt_end = rec + reclen - nparams_bytes - (nrargs * 4 if has_defaults else 0)
            if opt_start + 8 <= opt_end:
                help_off = self.i32(opt_start + 4)
            params = []
            pbase = rec + reclen - nparams_bytes
            for j in range(nrargs):
                pdt, pname, pflags = struct.unpack_from("<3i", self.d, pbase + j * 12)
                params.append({
                    "name": self.name(pname) if pname != -1 else None,
                    "type": self.tdesc(pdt),
                    "flags": [v for k, v in PARAMFLAGS.items() if pflags & k],
                })
            funcs.append({
                "name": self.name(names[i]),
                "memid": memids[i],
                "invkind": INVOKEKIND.get(invkind, str(invkind)),
                "returns": self.tdesc(datatype),
                "vtable_offset": vtoff,
                "params": params,
                "doc": self.string(help_off) if help_off not in (None, -1) else None,
                "funcflags": flags & 0xFFFF,
            })
            rec += reclen
        for k in range(cvars):
            i = cfuncs + k
            info = self.i32(rec)
            reclen = info & 0xFFFF
            datatype, flags, varkind_raw, _sz, oValue = struct.unpack_from("<iihhi", self.d, rec + 4)
            varkind = varkind_raw & 0xF
            value = None
            if varkind == 2:  # VAR_CONST
                if oValue < 0:
                    # packed constant (Wine MSFT_ReadValue): VT in bits 26..30, value in bits 0..25
                    value = oValue & 0x3FFFFFF
                else:
                    o2 = self.seg["CustData"][0] + oValue
                    vt = struct.unpack_from("<h", self.d, o2)[0]
                    if vt in (3, 22, 19, 23):
                        value = struct.unpack_from("<i", self.d, o2 + 2)[0]
                    elif vt == 8:
                        n = struct.unpack_from("<i", self.d, o2 + 2)[0]
                        value = self.d[o2 + 6:o2 + 6 + n].decode("latin-1")
                    else:
                        value = "vt%d@%d" % (vt, oValue)
            vars_.append({"name": self.name(names[i]), "memid": memids[i],
                          "type": self.tdesc(datatype), "value": value,
                          "varkind": varkind})
            rec += reclen
        return funcs, vars_

    def impl_types(self, base, kind):
        if kind == "coclass":
            out = []
            o = base["datatype1"]
            base_off = self.seg["RefTab"][0]
            seen = 0
            while o != -1 and seen < 64:
                reftype, flags, _cd, onext = struct.unpack_from("<4i", self.d, base_off + o)
                out.append({"name": self.href_name(reftype), "flags": flags})
                o = onext
                seen += 1
            return out
        if kind == "alias":
            return [{"alias_of": self.tdesc(base["datatype1"])}]
        if base["datatype1"] != -1:
            return [{"name": self.href_name(base["datatype1"])}]
        return []

    def dump(self):
        lib = {
            "libid": self.guid(self.posguid),
            "name": self.name(self.NameOffset),
            "doc": self.string(self.helpstring),
            "version": "%d.%d" % (self.version & 0xFFFF, (self.version >> 16) & 0xFFFF),
            "lcid": self.lcid,
            "types": [],
        }
        for idx in range(self.nrtypeinfos):
            base = self.typeinfo_base(idx)
            kind = TKIND.get(base["typekind"] & 0xF, str(base["typekind"]))
            funcs, vars_ = self.members(base)
            lib["types"].append({
                "index": idx,
                "name": self.name(base["NameOffset"]),
                "kind": kind,
                "guid": self.guid(base["posguid"]),
                "flags": [v for k, v in TYPEFLAGS.items() if base["flags"] & k],
                "doc": self.string(base["docstringoffs"]),
                "inherits": self.impl_types(base, kind),
                "cbSizeVft": base["cbSizeVft"],
                "functions": funcs,
                "variables": vars_,
            })
        return lib


def to_text(lib):
    out = ["// %s  libid={%s}  version %s" % (lib["name"], lib["libid"], lib["version"]),
           "// %s" % (lib["doc"] or ""), ""]
    for t in lib["types"]:
        inh = ", ".join(i.get("name") or i.get("alias_of") or "?" for i in t["inherits"])
        out.append("%s %s%s  {%s} [%s]" % (t["kind"], t["name"], (" : " + inh) if inh else "",
                                          t["guid"], ",".join(t["flags"])))
        if t["doc"]:
            out.append("    // " + t["doc"])
        for v in t["variables"]:
            if t["kind"] == "enum":
                out.append("    %s = %s" % (v["name"], v["value"]))
            else:
                out.append("    %s %s;" % (v["type"], v["name"]))
        for f in t["functions"]:
            ps = []
            for p in f["params"]:
                ps.append("[%s] %s %s" % (",".join(p["flags"]), p["type"], p["name"] or "_"))
            out.append("    [%s] %s %s(%s)%s" % (f["invkind"], f["returns"], f["name"], ", ".join(ps),
                                                ("  // " + f["doc"]) if f["doc"] else ""))
        out.append("")
    return "\n".join(out)


if __name__ == "__main__":
    tlb = Tlb(load_tlb_bytes(sys.argv[1]))
    lib = tlb.dump()
    with open(sys.argv[2], "w", encoding="utf-8") as fh:
        json.dump(lib, fh, ensure_ascii=False, indent=1)
    if len(sys.argv) > 3:
        with open(sys.argv[3], "w", encoding="utf-8") as fh:
            fh.write(to_text(lib))
    kinds = {}
    for t in lib["types"]:
        kinds[t["kind"]] = kinds.get(t["kind"], 0) + 1
    print(lib["name"], lib["libid"], lib["version"], kinds)
