using System.Text.Json;
using System.Text.Json.Serialization;

namespace TiaOpenness.Contracts.Rpc
{
    /// <summary>A JSON-RPC request, newline-delimited on the bridge's stdin.</summary>
    public class RpcRequest
    {
        [JsonPropertyName("jsonrpc")] public string? JsonRpc { get; set; } = "2.0";
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("method")] public string? Method { get; set; }
        [JsonPropertyName("params")] public JsonElement? Params { get; set; }
    }

    /// <summary>A JSON-RPC error payload.</summary>
    public class RpcError
    {
        [JsonPropertyName("code")] public int Code { get; set; }
        [JsonPropertyName("message")] public string? Message { get; set; }
        [JsonPropertyName("data"), JsonConverter(typeof(BridgeJson.PresentJsonElementConverter))] public JsonElement? Data { get; set; }
    }

    /// <summary>A JSON-RPC response, newline-delimited on the bridge's stdout.</summary>
    public class RpcResponse
    {
        [JsonPropertyName("jsonrpc")] public string? JsonRpc { get; set; } = "2.0";
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("result"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull),
                JsonConverter(typeof(BridgeJson.PresentJsonElementConverter))] public JsonElement
            ? Result { get; set; }
        [JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public RpcError? Error { get; set; }

        public static RpcResponse Ok(string id, JsonElement? result)
        {
            return new RpcResponse { Id = id, Result = result ?? BridgeJson.ToElement(null) };
        }

        public static RpcResponse Fail(string id, int code, string message, JsonElement? data = null)
        {
            return new RpcResponse { Id = id, Error = new RpcError { Code = code, Message = message, Data = data } };
        }
    }

    /// <summary>Payload of the <c>progress</c> notification.</summary>
    public class ProgressPayload
    {
        [JsonPropertyName("operation")] public string? Operation { get; set; }
        [JsonPropertyName("current")] public int Current { get; set; }
        [JsonPropertyName("total")] public int Total { get; set; }
        [JsonPropertyName("message")] public string? Message { get; set; }
    }
}
