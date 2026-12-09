using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

/// <summary>End-to-end tests of the protocol host over in-memory pipes (no Renga needed).</summary>
public sealed class HostTests : ServiceTestBase
{
    private async Task<List<JsonElement>> Exchange(BridgeOptions options, params string[] lines)
    {
        using var input = new AnonymousPipeServerStream(PipeDirection.Out);
        using var inputClient = new AnonymousPipeClientStream(PipeDirection.In, input.ClientSafePipeHandle);
        var output = new MemoryStream();
        var host = BridgeHost.ServeAsync(inputClient, output, options, Model.Provider());
        var payload = Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n");
        await input.WriteAsync(payload);
        await input.FlushAsync();
        input.Dispose(); // EOF → host finishes in-flight work and exits
        var code = await host;
        Assert.Equal(0, code);
        return Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l =>
            {
                using var d = JsonDocument.Parse(l);
                return d.RootElement.Clone();
            }).ToList();
    }

    [Fact]
    public async Task Host_sends_ready_event_and_answers_requests()
    {
        var messages = await Exchange(new BridgeOptions(),
            "{\"v\":1,\"id\":\"1\",\"method\":\"system.ping\"}",
            "{\"v\":1,\"id\":\"2\",\"method\":\"elements.list\",\"params\":{\"types\":[\"Door\"]}}");
        Assert.Equal("ready", messages[0].GetProperty("event").GetString());
        var byId = messages.Skip(1).ToDictionary(m => m.GetProperty("id").GetString()!);
        Assert.True(byId["1"].GetProperty("result").GetProperty("pong").GetBoolean());
        Assert.Equal(1, byId["2"].GetProperty("result").GetProperty("total_matched").GetInt32());
    }

    [Fact]
    public async Task Host_survives_garbage_and_oversized_lines()
    {
        var options = new BridgeOptions { MaxRequestBytes = 256 };
        var messages = await Exchange(options,
            "this is not json",
            "{\"v\":1,\"id\":\"x\",\"method\":\"system.ping\",\"params\":{\"pad\":\"" + new string('p', 1000) + "\"}}",
            "{\"v\":1,\"id\":\"ok\",\"method\":\"system.ping\"}");
        var responses = messages.Skip(1).ToList();
        Assert.Equal(ErrorCodes.ProtocolError, responses[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(ErrorCodes.MessageTooLarge, responses[1].GetProperty("error").GetProperty("code").GetString());
        Assert.True(responses[2].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Host_reports_unknown_method_and_no_project()
    {
        Model.HasProject = false;
        var messages = await Exchange(new BridgeOptions(),
            "{\"v\":1,\"id\":\"a\",\"method\":\"code.execute\"}",
            "{\"v\":1,\"id\":\"b\",\"method\":\"project.info\"}");
        var byId = messages.Skip(1).ToDictionary(m => m.GetProperty("id").GetString()!);
        Assert.Equal(ErrorCodes.UnknownMethod, byId["a"].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(ErrorCodes.NoProject, byId["b"].GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Registry_contains_only_fixed_operations()
    {
        var names = Methods.CreateRegistry().Names.Order(StringComparer.Ordinal).ToList();
        var expected = new[]
        {
            "application.info", "connection.status", "elements.create", "elements.delete", "elements.geometry", "elements.get",
            "elements.interfaces", "elements.list", "elements.materials", "elements.move", "elements.parameters", "elements.properties",
            "elements.quantities", "elements.search", "levels.list", "materials.list", "mep.connect", "mep.ports", "model.snapshot", "model.statistics", "model.summary",
            "parameters.set", "project.export_ifc", "project.info", "project.properties", "project.save", "properties.assign",
            "properties.register", "properties.set", "roof.set_slopes", "rooms.list", "selection.get", "styles.assign", "styles.create", "styles.list", "styles.parameters", "styles.set_parameters", "system.ping", "types.categories",
        };
        Assert.Equal(string.Join(",", expected), string.Join(",", names));
        Assert.False(Methods.CreateRegistry().Get("project.export_ifc").IsWrite, "IFC export does not change the model");
        Assert.False(Methods.CreateRegistry().Get("mep.ports").IsWrite);
        Assert.True(Methods.CreateRegistry().Get("mep.connect").IsWrite);
        Assert.True(Methods.CreateRegistry().Get("roof.set_slopes").IsWrite);
        Assert.False(names.Any(n => n.Contains("exec", StringComparison.OrdinalIgnoreCase) || n.Contains("script", StringComparison.OrdinalIgnoreCase) || n.Contains("code", StringComparison.OrdinalIgnoreCase)));
        var writes = new[] { "properties.set", "properties.register", "properties.assign", "parameters.set", "elements.create", "elements.move", "elements.delete", "project.save" };
        foreach (var w in writes)
        {
            Assert.True(Methods.CreateRegistry().Get(w).IsWrite, w);
        }
    }

    [Fact]
    public void Logging_goes_to_stderr_writer_not_stdout()
    {
        var sb = new StringWriter();
        Logging.Log.SetWriter(sb);
        try
        {
            Logging.Log.MinLevel = Logging.LogLevel.Info;
            Logging.Log.Info("hello\nworld");
            Logging.Log.Debug("hidden");
        }
        finally
        {
            Logging.Log.SetWriter(TextWriter.Null);
        }

        var text = sb.ToString();
        Assert.Contains("[bridge] INFO hello world", text);
        Assert.False(text.Contains("hidden", StringComparison.Ordinal));
        Assert.Equal(1, text.Count(c => c == '\n'));
    }
}
