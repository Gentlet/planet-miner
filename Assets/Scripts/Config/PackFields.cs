using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

/// <summary>팩 작성자가 지정한 필드만 허용한다. 호출부의 물음표는 생략 가능한 필드를 나타낸다.</summary>
internal static class PackFields
{
    internal static JObject ObjectValue(JToken value) =>
        value as JObject ?? throw new InvalidDataException($"{value.Path} / 객체 필요");

    internal static JArray ArrayField(JObject row, string name) =>
        row[name] as JArray ?? throw new InvalidDataException($"{row.Path}.{name} / 배열 필요");

    internal static void RequireFields(JObject row, params string[] names)
    {
        foreach (var property in row.Properties())
        {
            if (property.Name.EndsWith("?", StringComparison.Ordinal) ||
                !names.Contains(property.Name) && !names.Contains(property.Name + "?"))
            {
                throw new InvalidDataException($"{property.Path} / 지원하지 않는 필드");
            }
        }
        foreach (string name in names)
        {
            if (!name.EndsWith("?", StringComparison.Ordinal) && row[name] == null)
            {
                throw new InvalidDataException($"{row.Path}.{name} / 필드 누락");
            }
        }
    }

    internal static bool BooleanValue(JToken token) =>
        token?.Type == JTokenType.Boolean ? (bool)token : throw new InvalidDataException($"{token?.Path} / true 또는 false가 필요합니다.");

    internal static int InRange(JToken token, int minimum, int maximum)
    {
        int value = Integer(token);
        return value >= minimum && value <= maximum ? value :
            throw new InvalidDataException($"{token.Path} / {minimum}~{maximum} 정수가 필요합니다.");
    }

    internal static int Integer(JToken token) =>
        token.Type == JTokenType.Integer && int.TryParse(token.ToString(), out int n)
            ? n : throw new InvalidDataException($"{token.Path} / 정수 필요");

    // 제작 실행의 최소 시간과 동일하다. 1분을 넘는 연구는 여러 주기로 나누어 정의한다.
    internal static float Duration(JToken token) => NumberInRange(token, 0.01, 60);
    // 유체 이송과 레시피는 double을 사용한다. 허용 범위 검사 후 단정밀도로 변환하지 않는다.
    internal static double FluidQuantity(JToken token)
    {
        if ((token.Type is JTokenType.Float or JTokenType.Integer) && (double)token >= 0.001d && (double)token <= 1000000d)
        {
            return (double)token;
        }
        throw new InvalidDataException($"{token.Path} / 0.001~1000000 필요");
    }

    internal static float Positive(JToken token) => NumberInRange(token, 0.001, 1000000);

    internal static float NumberInRange(JToken token, double minimum, double maximum)
    {
        if ((token.Type is JTokenType.Float or JTokenType.Integer) && (double)token >= minimum && (double)token <= maximum)
        {
            return (float)token;
        }
        throw new InvalidDataException($"{token.Path} / {minimum}~{maximum} 필요");
    }

    internal static string RequireString(JToken token) =>
        token?.Type == JTokenType.String ? (string)token : throw new InvalidDataException($"{token?.Path ?? "id"} / 문자열 필요");

    internal static string Label(JToken token, int capacity)
    {
        string text = RequireString(token);
        if (string.IsNullOrWhiteSpace(text) || text.Contains("<") || text.Any(char.IsControl) || Encoding.UTF8.GetByteCount(text) > capacity)
        {
            throw new InvalidDataException($"{token.Path} / 일반 텍스트 1~{capacity}바이트 필요");
        }
        return text;
    }
}
