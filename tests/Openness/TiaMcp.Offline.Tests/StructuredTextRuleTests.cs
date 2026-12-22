using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Construction;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    // Issue 47: whatever the StructuredText builder refuses, validation refuses at the field. Validation is narrower in the cases
    // listed in Foundation_is_narrower_than_the_builder.
    public sealed class StructuredTextRuleTests
    {
        private static string Spec(string operation) => "{\"operations\":[" + operation + "]}";
        private static string Row(object value) => Spec(JsonSerializer.Serialize(value));
        private static Error? Validated(string json) => new ConstructionInput<StructuredTextSpec>(ConstructionProfile.Foundation).Read(json, "spec").Error;
        private static string Built(string json) => ConstructionAdapter.BuildCandidate(
            V4Json.Deserialize<StructuredTextSpec>(json), "21", ConstructionProfile.FullEngine).Xml;

        [Theory]
        [InlineData("#Button", true)]
        [InlineData("Button", true)]
        [InlineData("_a1", true)]
        [InlineData("#trig.Q", true)]
        [InlineData("#电机.启动", true)]
        [InlineData("Über", true)]
        [InlineData("\"I_Start\"", true)]
        [InlineData("\"DB Line 1.Motor on\"", true)]
        [InlineData("\"Start-Stop (left)\"", true)]
        [InlineData("\"Start\" AND #Button", false)]
        [InlineData("\"Start\" AND \"Button\"", false)]
        [InlineData("NOT \"DB\".Button", false)]
        [InlineData("#\"My Button\"", false)]
        [InlineData("\"DB\".x[2].Button", false)]
        [InlineData("\"DB\".Button.%X0", false)]
        [InlineData("\"DB", false)]
        [InlineData("\"DB..Button\"", false)]
        [InlineData("\"\"", false)]
        [InlineData("#Button AND #Stop", false)]
        [InlineData("NOT #Button", false)]
        [InlineData("#Button.x + 1", false)]
        [InlineData("(#Button)", false)]
        [InlineData("#list[1]", false)]
        [InlineData("5", false)]
        [InlineData("1.5", false)]
        [InlineData("TRUE", false)]
        [InlineData("#false", false)]
        public void Validation_and_builder_agree_on_a_symbol(string symbol, bool accepted)
        {
            var rows = new List<(string Json, string Field)>
            {
                (Row(new { op = "if", condition = symbol }), "/condition"),
                (Row(new { op = "assign", target = symbol, literalValue = "1" }), "/target"),
                (Row(new { op = "assign", target = "a", source = symbol }), "/source"),
                (Row(new { op = "symbol", name = symbol }), "/name"),
                (Row(new { op = "line", items = new[] { new { sym = symbol } } }), "/items/0")
            };
            foreach (var (json, field) in rows)
            {
                var error = Validated(json);
                Assert.Equal(accepted, error == null);
                Assert.Equal(accepted, Record.Exception(() => Built(json)) == null);
                if (error == null) continue;
                var details = Assert.IsType<InvalidArgumentDetails>(error.Details);
                Assert.Equal("/spec/operations/0" + field, details.Parameter);
                Assert.Equal(symbol.Contains('"') ? "one quoted global name" : "one variable name", details.Expected);
                Assert.DoesNotContain("Button", error.Message);
            }
        }

        [Theory]
        [InlineData("\"DB\".member", "DB,member")]
        [InlineData("\"DB.m1\".m2", "DB,m1,m2")]
        [InlineData("\"DB\".\"Motor on\"", "DB,Motor on")]
        public void Foundation_is_narrower_than_the_builder(string symbol, string components)
        {
            string json = Row(new { op = "symbol", name = symbol });
            Assert.Equal("one quoted global name", Assert.IsType<InvalidArgumentDetails>(Validated(json)!.Details).Expected);
            Assert.Equal(components, string.Join(",", XElement.Parse(Built(json)).Descendants()
                .Where(e => e.Name.LocalName == "Component").Select(e => (string)e.Attribute("Name")!)));
        }

        [Theory]
        [InlineData("TRUE", true)]
        [InlineData("-1.5E3", true)]
        [InlineData("16#FF", true)]
        [InlineData("INT#16#0F", true)]
        [InlineData("T#5s_200ms", true)]
        [InlineData("DT#2026-12-21-08:00:00", true)]
        [InlineData("P#DB1.DBX0.0 BYTE 10", true)]
        [InlineData("'say \"hi\" to #1 #a'", true)]
        [InlineData("STRING#'it''s #x'", true)]
        [InlineData("'$'#x \"y\"'", true)]
        [InlineData("'open #x", true)]
        [InlineData("NOT TRUE", true)]
        [InlineData("\"MyConst\"", true)]
        [InlineData("#MY_CONST", true)]
        [InlineData("#\"My const\"", true)]
        [InlineData("\"MyType\"#Red", true)]
        [InlineData("MyType#Red", true)]
        [InlineData("NOT #Button", false)]
        [InlineData("NOT#Button", false)]
        [InlineData("\"MyConst\" + 1", false)]
        [InlineData("#Button AND #Stop", false)]
        [InlineData("T#5s + #Button", false)]
        [InlineData("-(#Button)", false)]
        [InlineData("\"DB\".Button", false)]
        [InlineData("'a' + \"Button\"", false)]
        [InlineData("a\n\t<&\"' 中文 b", true)]
        [InlineData("5\"", true)]
        [InlineData("#\"open", true)]
        [InlineData("\"open #Button", false)]
        public void Only_a_literal_that_names_a_variable_is_refused(string literal, bool accepted)
        {
            foreach (var (json, field) in new[]
            {
                (Row(new { op = "assign", target = "a", literalValue = literal }), "/literalValue"),
                (Row(new { op = "literal", value = literal }), "/value"),
                (Row(new { op = "line", items = new[] { new { lit = literal } } }), "/items/0")
            })
            {
                var error = Validated(json);
                Assert.Equal(accepted, error == null);
                Assert.Equal(accepted, Record.Exception(() => Built(json)) == null);
                if (error == null) { Assert.Contains(literal, XElement.Parse(Built(json)).Value); continue; }
                var details = Assert.IsType<InvalidArgumentDetails>(error.Details);
                Assert.Equal(("/spec/operations/0" + field, "one constant"), (details.Parameter, details.Expected));
                Assert.DoesNotContain("Button", error.Message);
            }
        }

        [Theory]
        [InlineData("token", "THEN", false)]
        [InlineData("token", "else", false)]
        [InlineData("token", "DO", false)]
        [InlineData("token", " THEN", false)]
        [InlineData("raw", "THEN ", false)]
        [InlineData("token", "; ", false)]
        [InlineData("token", "OF", false)]
        [InlineData("raw", "REPEAT", false)]
        [InlineData("token", "END_CASE", true)]
        [InlineData("token", ")", true)]
        [InlineData("token", ":", true)]
        [InlineData("sym", "THEN", true)]
        [InlineData("lit", "1", true)]
        [InlineData("raw", ";", false)]
        public void A_line_that_opens_a_branch_gets_no_semicolon(string kind, string text, bool semicolon)
        {
            string json = Row(new { op = "line", items = new[] { new Dictionary<string, string> { [kind] = text } } });
            var tokens = XElement.Parse(Built(json)).Elements().Where(e => e.Name.LocalName == "Token").Select(e => (string)e.Attribute("Text")!).ToArray();
            var own = kind is "token" or "raw" ? new[] { text } : Array.Empty<string>();
            Assert.Equal(own.Concat(semicolon ? new[] { ";" } : Array.Empty<string>()), tokens);
        }

        [Fact]
        public void The_builder_message_never_repeats_the_input()
        {
            foreach (string json in new[] { Row(new { op = "if", condition = "#Secret AND #b" }), Row(new { op = "literal", value = "NOT #Secret" }) })
                Assert.DoesNotContain("Secret", Assert.ThrowsAny<ArgumentException>(() => Built(json)).Message);
        }
    }
}
