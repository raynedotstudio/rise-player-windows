using System;
using System.Collections.Generic;
using System.Globalization;

namespace Rise.Visualiser;

// The small expression language that MilkDrop and AVS presets share: "name = expression" statements over named doubles.
internal static class PresetScript
{
    // Splits preset lines into single statements, dropping // comments.
    internal static void Split(IEnumerable<string> lines, List<string> dest)
    {
        foreach (var line in lines)
        {
            var clean = line;
            var comment = clean.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) clean = clean[..comment];
            foreach (var part in clean.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                dest.Add(part);
        }
    }

    // Runs one assignment. Text that is not an assignment, and results that are not finite, are ignored.
    internal static void Run(Dictionary<string, double> scope, string stmt)
    {
        var eq = stmt.IndexOf('=');
        if (eq <= 0) return;
        var name = stmt[..eq].Trim();
        var expr = stmt[(eq + 1)..].Trim();
        var pos = 0;
        var value = ParseExpr(scope, expr, ref pos);
        if (double.IsFinite(value)) scope[name] = value;
    }

    private static double ParseExpr(Dictionary<string, double> scope, string s, ref int p)
    {
        var left = ParseTerm(scope, s, ref p);
        while (p < s.Length)
        {
            SkipWs(s, ref p);
            if (p >= s.Length) break;
            var op = s[p];
            if (op is '+' or '-') { p++; var r = ParseTerm(scope, s, ref p); left = op == '+' ? left + r : left - r; }
            else break;
        }
        return left;
    }

    private static double ParseTerm(Dictionary<string, double> scope, string s, ref int p)
    {
        var left = ParsePower(scope, s, ref p);
        while (p < s.Length)
        {
            SkipWs(s, ref p);
            if (p >= s.Length) break;
            var op = s[p];
            if (op is '*' or '/' or '%')
            {
                p++;
                var r = ParsePower(scope, s, ref p);
                left = op switch
                {
                    '*' => left * r,
                    '/' => Math.Abs(r) > 1e-9 ? left / r : 0,
                    _ => Math.Abs(r) > 1e-9 ? left % r : 0
                };
            }
            else break;
        }
        return left;
    }

    private static double ParsePower(Dictionary<string, double> scope, string s, ref int p)
    {
        var left = ParseUnary(scope, s, ref p);
        SkipWs(s, ref p);
        if (p < s.Length && s[p] == '^') { p++; return Math.Pow(left, ParsePower(scope, s, ref p)); }
        return left;
    }

    private static double ParseUnary(Dictionary<string, double> scope, string s, ref int p)
    {
        SkipWs(s, ref p);
        if (p < s.Length && s[p] == '-') { p++; return -ParseUnary(scope, s, ref p); }
        if (p < s.Length && s[p] == '+') { p++; return ParseUnary(scope, s, ref p); }
        return ParsePrimary(scope, s, ref p);
    }

    private static double ParsePrimary(Dictionary<string, double> scope, string s, ref int p)
    {
        SkipWs(s, ref p);
        if (p >= s.Length) return 0;

        if (s[p] == '(')
        {
            p++;
            var v = ParseExpr(scope, s, ref p);
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == ')') p++;
            return v;
        }

        if (char.IsDigit(s[p]) || s[p] == '.')
        {
            var start = p;
            while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '.')) p++;
            return double.TryParse(s[start..p], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        }

        if (char.IsLetter(s[p]) || s[p] == '_')
        {
            var start = p;
            while (p < s.Length && (char.IsLetterOrDigit(s[p]) || s[p] == '_')) p++;
            var ident = s[start..p];
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == '(')
            {
                p++;
                var args = new List<double>();
                while (p < s.Length)
                {
                    args.Add(ParseExpr(scope, s, ref p));
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == ',') { p++; continue; }
                    if (p < s.Length && s[p] == ')') { p++; break; }
                    break;
                }
                return EvalFunc(ident, args);
            }
            return scope.GetValueOrDefault(ident, 0.0);
        }

        p++;
        return 0;
    }

    private static double EvalFunc(string fn, List<double> args)
    {
        double a0 = args.Count > 0 ? args[0] : 0;
        double a1 = args.Count > 1 ? args[1] : 0;
        double a2 = args.Count > 2 ? args[2] : 0;
        return fn.ToLowerInvariant() switch
        {
            "sin" => Math.Sin(a0),
            "cos" => Math.Cos(a0),
            "tan" => Math.Tan(a0),
            "asin" => Math.Asin(Math.Clamp(a0, -1, 1)),
            "acos" => Math.Acos(Math.Clamp(a0, -1, 1)),
            "atan" => Math.Atan(a0),
            "atan2" => Math.Atan2(a0, a1),
            "abs" => Math.Abs(a0),
            "sqrt" => Math.Sqrt(Math.Max(0, a0)),
            "sqr" => a0 * a0,
            "int" => Math.Floor(a0),
            "log" => Math.Log(Math.Max(1e-9, a0)),
            "exp" => Math.Exp(Math.Clamp(a0, -20, 20)),
            "pow" => Math.Pow(a0, a1),
            "min" => Math.Min(a0, a1),
            "max" => Math.Max(a0, a1),
            "below" => a0 < a1 ? 1.0 : 0.0,
            "above" => a0 > a1 ? 1.0 : 0.0,
            "equal" => Math.Abs(a0 - a1) < 1e-6 ? 1.0 : 0.0,
            "bnot" => Math.Abs(a0) < 1e-9 ? 1.0 : 0.0,
            "band" => Math.Abs(a0) > 1e-9 && Math.Abs(a1) > 1e-9 ? 1.0 : 0.0,
            "bor" => Math.Abs(a0) > 1e-9 || Math.Abs(a1) > 1e-9 ? 1.0 : 0.0,
            "if" => Math.Abs(a0) > 1e-9 ? a1 : a2,
            "sigmoid" => 1.0 / (1.0 + Math.Exp(-a0 * Math.Max(0.01, a1))),
            "rand" => Random.Shared.NextDouble() * Math.Max(1.0, a0),
            _ => a0
        };
    }

    private static void SkipWs(string s, ref int p)
    {
        while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
    }
}
