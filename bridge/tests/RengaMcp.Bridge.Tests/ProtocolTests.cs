using System.Text;
using System.Text.Json;
using RengaMcp.Bridge.Connection;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public void Parser_accepts_valid_request()
    {
        var (req, err) = RequestParser.Parse("{\"v\":1,\"id\":\"7\",\"method\":\"elements.list\",\"params\":{\"limit\":5},\"timeout_ms\":5000}");
        Assert.Null(err);
        var r = Assert.NotNull(req);
        Assert.Equal("7", r.Id);
        Assert.Equal("elements.list", r.Method);
        Assert.Equal(5000, r.TimeoutMs);
        Assert.Equal(5, r.Params.GetProperty("limit").GetInt32());
    }

    [Fact]
    public void Parser_accepts_numeric_id_and_missing_params()
    {
        var (req, err) = RequestParser.Parse("{\"v\":1,\"id\":42,\"method\":\"system.ping\"}");
        Assert.Null(err);
        Assert.Equal("42", req!.Id);
        Assert.Equal(JsonValueKind.Object, req.Params.ValueKind);
    }

    [Fact]
    public void Parser_rejects_malformed_json()
    {
        var (req, err) = RequestParser.Parse("{\"v\":1,\"id\":");
        Assert.Null(req);
        Assert.Equal(ErrorCodes.ProtocolError, err!.Error!.Code);
        Assert.Null(err.Id);
    }

    [Fact]
    public void Parser_rejects_non_object_and_missing_id()
    {
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse("[1,2]").Error!.Error!.Code);
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse("{\"v\":1,\"method\":\"a.b\"}").Error!.Error!.Code);
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse("{\"v\":1,\"id\":\"\",\"method\":\"a.b\"}").Error!.Error!.Code);
    }

    [Fact]
    public void Parser_rejects_wrong_version_with_id_echo()
    {
        var (_, err) = RequestParser.Parse("{\"v\":2,\"id\":\"9\",\"method\":\"a.b\"}");
        Assert.Equal("9", err!.Id);
        Assert.Contains("version", err.Error!.Message);
    }

    [Fact]
    public void Parser_rejects_bad_method_params_and_timeout()
    {
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse("{\"v\":1,\"id\":\"1\",\"method\":\"rm -rf\"}").Error!.Error!.Code);
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse("{\"v\":1,\"id\":\"1\",\"method\":\"a.b\",\"params\":[1]}").Error!.Error!.Code);
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse("{\"v\":1,\"id\":\"1\",\"method\":\"a.b\",\"timeout_ms\":5}").Error!.Error!.Code);
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse("{\"v\":1,\"id\":\"1\",\"method\":\"a.b\",\"timeout_ms\":\"x\"}").Error!.Error!.Code);
    }

    [Fact]
    public void Parser_rejects_overlong_id()
    {
        var id = new string('x', 65);
        Assert.Equal(ErrorCodes.ProtocolError, RequestParser.Parse($"{{\"v\":1,\"id\":\"{id}\",\"method\":\"a.b\"}}").Error!.Error!.Code);
    }

    [Fact]
    public void LineReader_reads_lines_crlf_and_last_line_without_newline()
    {
        var reader = new BoundedLineReader(new MemoryStream(Encoding.UTF8.GetBytes("one\r\nдва\nthree")), 100);
        Assert.Equal("one", reader.ReadLine().Line);
        Assert.Equal("два", reader.ReadLine().Line);
        var last = reader.ReadLine();
        Assert.Equal("three", last.Line);
        Assert.True(reader.ReadLine().EndOfStream);
    }

    [Fact]
    public void LineReader_skips_oversized_line_and_continues()
    {
        var big = new string('a', 500);
        var reader = new BoundedLineReader(new MemoryStream(Encoding.UTF8.GetBytes(big + "\nok\n")), 100);
        var first = reader.ReadLine();
        Assert.True(first.TooLong);
        Assert.Null(first.Line);
        Assert.Equal("ok", reader.ReadLine().Line);
    }

    [Fact]
    public void Writer_uses_snake_case_and_one_line_per_message()
    {
        var ms = new MemoryStream();
        var w = new ResponseWriter(ms, 1024 * 1024);
        w.Write(BridgeResponse.Success("1", new { total_matched = 3, SomeName = 1 }, 5));
        var text = Encoding.UTF8.GetString(ms.ToArray());
        Assert.True(text.EndsWith('\n'));
        Assert.Equal(1, text.Count(c => c == '\n'));
        using var doc = JsonDocument.Parse(text);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(5, doc.RootElement.GetProperty("meta").GetProperty("duration_ms").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("result").GetProperty("some_name").GetInt32());
    }

    [Fact]
    public void Writer_replaces_oversized_response_with_limit_error()
    {
        var ms = new MemoryStream();
        var w = new ResponseWriter(ms, 256);
        w.Write(BridgeResponse.Success("big", new { data = new string('x', 2000) }, 1));
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(ms.ToArray()));
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(ErrorCodes.LimitExceeded, doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("big", doc.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public void Rot_moniker_parser_reads_documented_format()
    {
        var info = Assert.NotNull(RotMonikerParser.Parse("!Renga Application, ver: 2.6, pid: 1234"));
        Assert.Equal("2.6", info.ApiVersion);
        Assert.Equal(1234, info.ProcessId);
        Assert.Null(RotMonikerParser.Parse("!{C94A380A-02F2-427B-8FD3-7D6572E16556}"));
        Assert.Null(RotMonikerParser.Parse("!Excel.Application"));
        Assert.Null(RotMonikerParser.Parse(string.Empty));
    }

    [Fact]
    public void Params_validates_types_ranges_and_limits()
    {
        using var doc = JsonDocument.Parse("{\"n\":5,\"s\":\"x\",\"b\":true,\"ids\":[1,2,3],\"bad\":\"1\"}");
        var p = new Params(doc.RootElement);
        Assert.Equal(5, p.GetInt("n"));
        Assert.Equal(7, p.GetInt("missing", 7));
        Assert.True(p.GetBool("b", false));
        Assert.Equal(3, p.GetIntArray("ids", 10).Count);
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => p.GetInt("bad"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => p.GetInt("n", null, 10));
        Assert.ThrowsCode(ErrorCodes.LimitExceeded, () => p.GetIntArray("ids", 2));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => p.GetString("required"));
    }
}
