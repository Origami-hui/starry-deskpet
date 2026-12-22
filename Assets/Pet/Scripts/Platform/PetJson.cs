using Newtonsoft.Json.Linq;

/// <summary>
/// Shared JSON helpers for DSH / WeChat / ASR protocol payloads.
///
/// Every protocol parser needs the same "JToken -> string, null-safe" conversion; four files
/// had their own private <c>Str</c> copy (and one of them crashed on a JSON null by returning
/// "None"/"" inconsistently). Centralising it keeps null handling identical everywhere.
/// </summary>
public static class PetJson
{
    /// <summary>JToken -> string; null / JSON null become "" (never "null").</summary>
    public static string Str(JToken token)
    {
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return "";
        return token.ToString();
    }

    /// <summary>
    /// Scalar JToken -> string, or null when the token is missing / null / an object / an array.
    /// Used by protocol parsers that test for "field absent" with a null check.
    /// </summary>
    public static string StrOrNull(JToken token)
    {
        if (token == null) return null;
        switch (token.Type)
        {
            case JTokenType.String: return (string)token;
            case JTokenType.Integer:
            case JTokenType.Float:
            case JTokenType.Boolean:
                return token.ToString();
            default: return null;
        }
    }

    /// <summary>String JToken only; anything else (numbers, booleans, null) becomes null.</summary>
    public static string StrStrict(JToken token)
    {
        if (token == null) return null;
        return token.Type == JTokenType.String ? (string)token : null;
    }

    /// <summary>Single-line, length-limited excerpt for UI / logs.</summary>
    public static string Clip(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r", "").Replace("\n", " ").Trim();
        return s.Length > max ? s.Substring(0, max) + "…" : s;
    }
}
