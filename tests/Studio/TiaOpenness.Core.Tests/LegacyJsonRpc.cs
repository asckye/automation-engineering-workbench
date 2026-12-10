// Frozen pre-migration RPC contracts; production uses System.Text.Json.
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TiaOpenness.Core.Tests.Legacy
{
    /// <summary>A JSON-RPC 2.0 request, newline-delimited on the bridge's stdin.</summary>
    public class RpcRequest
    {
        [JsonProperty("jsonrpc")] public string JsonRpc { get; set; } = "2.0";
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("method")] public string Method { get; set; }
        [JsonProperty("params")] public JObject Params { get; set; }
    }

    /// <summary>A JSON-RPC 2.0 error payload.</summary>
    public class RpcError
    {
        [JsonProperty("code")] public int Code { get; set; }
        [JsonProperty("message")] public string Message { get; set; }
        [JsonProperty("data")] public JToken Data { get; set; }
    }

    /// <summary>A JSON-RPC 2.0 response, newline-delimited on the bridge's stdout.</summary>
    public class RpcResponse
    {
        [JsonProperty("jsonrpc")] public string JsonRpc { get; set; } = "2.0";
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("result", NullValueHandling = NullValueHandling.Ignore)] public JToken Result { get; set; }
        [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)] public RpcError Error { get; set; }

        public static RpcResponse Ok(string id, JToken result)
        {
            return new RpcResponse { Id = id, Result = result ?? JValue.CreateNull() };
        }

        public static RpcResponse Fail(string id, int code, string message, JToken data = null)
        {
            return new RpcResponse { Id = id, Error = new RpcError { Code = code, Message = message, Data = data } };
        }
    }

    /// <summary>Payload of the <c>progress</c> notification.</summary>
    public class ProgressPayload
    {
        [JsonProperty("operation")] public string Operation { get; set; }
        [JsonProperty("current")] public int Current { get; set; }
        [JsonProperty("total")] public int Total { get; set; }
        [JsonProperty("message")] public string Message { get; set; }
    }

    /// <summary>Serializer settings shared by the bridge and its clients.</summary>
    public static class BridgeJson
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Include,
            DateParseHandling = DateParseHandling.DateTimeOffset,
            Converters = { new Newtonsoft.Json.Converters.StringEnumConverter() },
            Formatting = Formatting.None,
        };
    }
}
