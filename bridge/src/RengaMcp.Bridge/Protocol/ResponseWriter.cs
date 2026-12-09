using System.Text;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Protocol;

/// <summary>
/// Thread-safe writer of protocol lines to stdout. One JSON object per line.
/// Responses larger than the configured limit are replaced by a LIMIT_EXCEEDED error
/// so that the MCP server never has to buffer unbounded data.
/// </summary>
public sealed class ResponseWriter
{
    private readonly object gate = new();
    private readonly Stream output;
    private readonly int maxBytes;

    public ResponseWriter(Stream output, int maxBytes)
    {
        this.output = output;
        this.maxBytes = maxBytes;
    }

    public void Write(BridgeResponse response)
    {
        string json;
        try
        {
            json = Json.Serialize(response);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            Log.Error("Failed to serialize response " + response.Id + ": " + ex.Message);
            json = Json.Serialize(BridgeResponse.Failure(response.Id, ErrorCodes.Internal, "Result serialization failed: " + ex.Message));
        }

        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > maxBytes)
        {
            Log.Warn($"Response {response.Id} is {bytes.Length} bytes, above the limit {maxBytes}.");
            json = Json.Serialize(BridgeResponse.Failure(response.Id, ErrorCodes.LimitExceeded,
                "The result is too large for one response. Use paging (offset/limit) or narrower filters.",
                new { size_bytes = bytes.Length, limit_bytes = maxBytes }));
            bytes = Encoding.UTF8.GetBytes(json);
        }

        WriteRaw(bytes);
    }

    public void WriteEvent(object evt) => WriteRaw(Encoding.UTF8.GetBytes(Json.Serialize(evt)));

    private void WriteRaw(byte[] bytes)
    {
        lock (gate)
        {
            output.Write(bytes, 0, bytes.Length);
            output.WriteByte((byte)'\n');
            output.Flush();
        }
    }
}
