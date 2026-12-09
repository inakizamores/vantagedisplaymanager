using System.Globalization;

namespace Vantage.Core.Services;

/// <summary>
/// Reads a monitor's MCCS capabilities string — e.g.
/// <c>(prot(monitor)type(LCD)model(X)cmds(01 02 03)vcp(02 10 12 60(0F 11 12) D6(01 04)))</c> —
/// for the VCP codes it lists and the values each allows. Many monitors send none or lie in it,
/// so callers treat it as a hint, never as a gate.
/// </summary>
public static class VcpCapabilities
{
    /// <summary>VCP code → allowed values (empty when the string lists the code without values). Null if there is no vcp() section.</summary>
    public static Dictionary<byte, List<uint>>? Parse(string? capabilities)
    {
        if (string.IsNullOrWhiteSpace(capabilities))
            return null;

        var start = capabilities.IndexOf("vcp(", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return null;

        // The vcp( group, by matching parentheses (values are nested groups).
        var i = start + 4;
        var depth = 1;
        var end = i;
        for (; end < capabilities.Length && depth > 0; end++)
        {
            if (capabilities[end] == '(') depth++;
            else if (capabilities[end] == ')') depth--;
        }
        var body = capabilities[i..Math.Max(i, end - 1)];

        var result = new Dictionary<byte, List<uint>>();
        byte? last = null;
        var pos = 0;
        while (pos < body.Length)
        {
            var c = body[pos];
            if (char.IsWhiteSpace(c)) { pos++; continue; }

            if (c == '(')
            {
                // Values for the code just read.
                var close = body.IndexOf(')', pos);
                if (close < 0) close = body.Length;
                if (last is { } code)
                {
                    foreach (var token in body[(pos + 1)..close].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        // Some monitors run the values together too ("0F1112").
                        var pieces = token.Length > 2 && token.Length % 2 == 0
                            ? Enumerable.Range(0, token.Length / 2).Select(k => token.Substring(k * 2, 2))
                            : [token];
                        foreach (var piece in pieces)
                            if (uint.TryParse(piece, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) && !result[code].Contains(v))
                                result[code].Add(v);
                    }
                }
                pos = close + 1;
                continue;
            }

            // A code: hex digits, usually two (some monitors run them together: "1012").
            var len = 0;
            while (pos + len < body.Length && Uri.IsHexDigit(body[pos + len])) len++;
            if (len == 0) { pos++; continue; }
            for (var k = 0; k + 2 <= len; k += 2)
            {
                var code = byte.Parse(body.AsSpan(pos + k, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                result.TryAdd(code, []);
                last = code;
            }
            pos += len;
        }
        return result;
    }

    /// <summary>MCCS input source values (VCP 0x60) and the names people know them by.</summary>
    public static IReadOnlyList<(uint Value, string Name)> StandardInputs { get; } =
    [
        (0x0F, "DisplayPort 1"),
        (0x10, "DisplayPort 2"),
        (0x11, "HDMI 1"),
        (0x12, "HDMI 2"),
        (0x1B, "USB-C"),
        (0x03, "DVI 1"),
        (0x04, "DVI 2"),
        (0x01, "VGA 1"),
        (0x02, "VGA 2"),
    ];

    /// <summary>A display name for an input value: the MCCS name when standard, else its hex code.</summary>
    public static string InputName(uint value)
    {
        var low = value & 0xFF;
        foreach (var (v, name) in StandardInputs)
            if (v == low)
                return name;
        return $"Input 0x{low:X2}";
    }

    /// <summary>
    /// Parses what someone typed for an input: a standard name ("HDMI 1", "hdmi1", "dp2", "usbc"),
    /// or a raw value ("0x11", "17", "x11"). Null when it is neither.
    /// </summary>
    public static uint? ParseInput(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = text.Trim().Replace(" ", "").Replace("-", "").ToUpperInvariant();

        foreach (var (v, name) in StandardInputs)
        {
            var n = name.Replace(" ", "").Replace("-", "").ToUpperInvariant();
            if (t == n || t == n.Replace("DISPLAYPORT", "DP"))
                return v;
        }
        if (t is "HDMI") return 0x11;
        if (t is "DP" or "DISPLAYPORT") return 0x0F;
        if (t is "USBC" or "TYPEC") return 0x1B;

        if (t.StartsWith("0X") && uint.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return hex <= 0xFF ? hex : null;
        if (t.StartsWith('X') && uint.TryParse(t[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hex))
            return hex <= 0xFF ? hex : null;
        if (uint.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec))
            return dec is > 0 and <= 0xFF ? dec : null;
        return null;
    }
}
