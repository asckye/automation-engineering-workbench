using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Contracts.Rpc;
using Xunit;
using Legacy = TiaOpenness.Core.Tests.Legacy;

namespace TiaOpenness.Core.Tests;

public sealed class BridgeJsonGoldenTests
{
    [Fact]
    public void Sync_rows_carry_the_names_of_opaque_SD_attributes_through_both_codecs()
    {
        var item = new SyncItem { Name = "Main", Outcome = "synchronized", NotCompared = ["VendorValue"] };
        Assert.Equal(item.NotCompared, BridgeJson.Deserialize<SyncItem>(OldJson(item)).NotCompared);
        Assert.Equal(item.NotCompared, JsonConvert.DeserializeObject<SyncItem>(BridgeJson.Serialize(item), Legacy.BridgeJson.Settings)!.NotCompared);
    }

    private static JObject ReadGolden()
    {
        using var stream = typeof(BridgeJsonGoldenTests).Assembly.GetManifestResourceStream(
            "TiaOpenness.Core.Tests.BridgeJsonGolden.json")!;
        using var reader = new StreamReader(stream);
        return (JObject)Parse(reader.ReadToEnd());
    }

    internal static JToken Parse(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
        return JToken.ReadFrom(reader);
    }

    internal static string OldJson(object? value) => JsonConvert.SerializeObject(value, Legacy.BridgeJson.Settings);

    private static Type DtoType(string name) => typeof(ProjectInfo).Assembly.GetTypes().Single(t => t.Name == name);
    private static Type OldType(Type type) => type.Namespace == typeof(RpcRequest).Namespace
        ? typeof(Legacy.RpcRequest).Assembly.GetType(typeof(Legacy.RpcRequest).Namespace + "." + type.Name)!
        : type;

    private static object? ReadNew(string json, Type type) => typeof(BridgeJson).GetMethods()
        .Single(m => m.Name == nameof(BridgeJson.Deserialize) && m.GetParameters()[0].ParameterType == typeof(string))
        .MakeGenericMethod(type).Invoke(null, new object[] { json });

    internal static object? Sample(Type type)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            var item = Sample(type.GetGenericArguments()[0]);
            var array = Array.CreateInstance(type.GetGenericArguments()[0], 1);
            array.SetValue(item, 0);
            return array;
        }
        return JsonConvert.DeserializeObject(ReadGolden()[type.Name]!.ToString(), type, Legacy.BridgeJson.Settings);
    }

    public static IEnumerable<object[]> Dtos() => ReadGolden().Properties().Select(p => new object[] { p.Name });

    [Fact]
    public void Golden_inventory_includes_every_contract_DTO()
    {
        var types = typeof(ProjectInfo).Assembly.GetExportedTypes()
            .Where(t => t.IsClass && !t.IsAbstract && !typeof(Exception).IsAssignableFrom(t)).Select(t => t.Name).OrderBy(n => n);
        Assert.Equal(types, ReadGolden().Properties().Select(p => p.Name).OrderBy(n => n));
    }

    [Theory]
    [MemberData(nameof(Dtos))]
    public void Every_DTO_has_a_populated_default_and_null_golden_in_both_codecs(string name)
    {
        var type = DtoType(name);
        var oldType = OldType(type);
        var golden = ReadGolden()[name]!.ToString();
        foreach (var json in new[] { golden, OldJson(Activator.CreateInstance(oldType)), "null" })
        {
            var oldObject = JsonConvert.DeserializeObject(json, oldType, Legacy.BridgeJson.Settings);
            var newObject = ReadNew(json, type);
            var oldWire = OldJson(oldObject);
            var newWire = BridgeJson.Serialize(newObject);
            Assert.True(JToken.DeepEquals(Parse(oldWire), Parse(newWire)), name + "\n" + oldWire + "\n" + newWire);

            // Both receiving codecs accept either sender, with no offset/kind loss
            // at the direct DTO boundary. The old client's extra date pass is below.
            foreach (var wire in new[] { oldWire, newWire })
            {
                var oldRead = JsonConvert.DeserializeObject(wire, oldType, Legacy.BridgeJson.Settings);
                var newRead = ReadNew(wire, type);
                Assert.Equal(Parse(oldWire).ToString(), Parse(OldJson(oldRead)).ToString());
                Assert.Equal(Parse(newWire).ToString(), Parse(BridgeJson.Serialize(newRead)).ToString());
                if (type == oldType) EqualObjects(oldObject, newRead);
            }
        }
    }

    private static void EqualObjects(object? expected, object? actual)
    {
        if (expected == null) { Assert.Null(actual); return; }
        Assert.NotNull(actual);
        if (expected is DateTimeOffset offset)
        {
            Assert.True(offset.EqualsExact(Assert.IsType<DateTimeOffset>(actual)));
        }
        else if (expected is DateTime date)
        {
            var value = Assert.IsType<DateTime>(actual);
            Assert.Equal(date.Ticks, value.Ticks);
            Assert.Equal(date.Kind, value.Kind);
        }
        else if (expected is string || expected.GetType().IsValueType) Assert.Equal(expected, actual);
        else if (expected is IEnumerable sequence)
        {
            var values = Assert.IsAssignableFrom<IEnumerable>(actual).Cast<object?>().ToArray();
            var originals = sequence.Cast<object?>().ToArray();
            Assert.Equal(originals.Length, values.Length);
            for (int i = 0; i < originals.Length; i++) EqualObjects(originals[i], values[i]);
        }
        else foreach (var property in expected.GetType().GetProperties())
            EqualObjects(property.GetValue(expected), property.GetValue(actual));
    }

    public static IEnumerable<object[]> Enums() => typeof(ProjectInfo).Assembly.GetExportedTypes()
        .Where(t => t.IsEnum).SelectMany(t => Enum.GetValues(t).Cast<object>()).Select(v => new[] { v });

    [Theory]
    [MemberData(nameof(Enums))]
    public void Enum_names_are_preserved(object value)
    {
        Assert.Equal("\"" + value + "\"", BridgeJson.Serialize(value));
        Assert.Equal(OldJson(value), BridgeJson.Serialize(value));
        Assert.Equal(value, ReadNew(OldJson(value), value.GetType()));
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void DateTime_keeps_ticks_kind_and_the_original_wire_format(DateTimeKind kind)
    {
        var value = new DateTime(2026, 1, 2, 3, 4, 5, kind).AddTicks(1234567);
        Assert.Equal(OldJson(value), BridgeJson.Serialize(value));
        EqualObjects(value, BridgeJson.Deserialize<DateTime>(OldJson(value)));
        EqualObjects(value, JsonConvert.DeserializeObject<DateTime>(BridgeJson.Serialize(value), Legacy.BridgeJson.Settings));
    }

    [Theory]
    [InlineData("2026-01-02T03:04:05.1234567Z")]
    [InlineData("2026-01-02T03:04:05+00:00")]
    [InlineData("2026-01-02T03:04:05+05:30")]
    [InlineData("2026-01-02T03:04:05-07:00")]
    [InlineData("2026-01-02T03:04:05")]
    public void Client_keeps_the_old_JObject_date_conversion(string date)
    {
        var json = "{\"CreationTime\":\"" + date + "\"}";
        var expected = JObject.Parse(json).ToObject<ProjectInfo>(Newtonsoft.Json.JsonSerializer.Create(Legacy.BridgeJson.Settings))!;
        var actual = BridgeJson.DeserializeClient<ProjectInfo>(BridgeJson.Deserialize<JsonElement>(json));
        EqualObjects(expected, actual);
    }

    [Fact]
    public void Success_null_is_explicit_and_error_and_success_remain_exclusive()
    {
        Assert.Equal(OldJson(Legacy.RpcResponse.Ok("1", null)), BridgeJson.Serialize(RpcResponse.Ok("1", null)));
        Assert.Equal(OldJson(Legacy.RpcResponse.Ok("1", null)),
            BridgeJson.Serialize(BridgeJson.Deserialize<RpcResponse>("{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"result\":null}")));
        Assert.Equal(OldJson(Legacy.RpcResponse.Fail("1", -32602, "missing")),
            BridgeJson.Serialize(RpcResponse.Fail("1", -32602, "missing")));
    }

    [Theory]
    [InlineData("\u001b", "\"\\u001b\"", "\"\\u001B\"")]
    [InlineData("😀", "\"😀\"", "\"\\uD83D\\uDE00\"")]
    [InlineData("\u00a0", "\"\u00a0\"", "\"\\u00A0\"")]
    public void Allowed_byte_differences_are_JSON_escapes_accepted_by_both_receivers(string value, string oldWire, string newWire)
    {
        Assert.Equal(oldWire, OldJson(value));
        Assert.Equal(newWire, BridgeJson.Serialize(value));
        Assert.Equal(value, BridgeJson.Deserialize<string>(oldWire));
        Assert.Equal(value, JsonConvert.DeserializeObject<string>(newWire, Legacy.BridgeJson.Settings));
    }

    [Theory]
    [InlineData("2026-01-02T03:04:05Z")]
    [InlineData("2026-01-02T03:04:05+05:30")]
    public void Date_like_UI_strings_keep_the_previous_client_text(string value)
    {
        var json = "{\"Name\":\"" + value + "\"}";
        var expected = JObject.Parse(json).ToObject<ProjectInfo>(Newtonsoft.Json.JsonSerializer.Create(Legacy.BridgeJson.Settings))!;
        var actual = BridgeJson.DeserializeClient<ProjectInfo>(BridgeJson.Deserialize<JsonElement>(json));
        Assert.Equal(expected.Name, actual.Name);
    }
}
