using System.Globalization;

namespace RayTuned.Core;

/// <summary>
/// A definition's conversion formula, e.g. "x*0.0078125" or "(x-128)/2". Only numbers, x, + - * / % and brackets
/// are allowed: nothing from a definition file is ever run as code. (% is remainder, used by some logger
/// conversions to read a signed byte, e.g. "((x+128)%256-128)*0.35".)
/// </summary>
public sealed class ScalingExpr
{
    private abstract record Node;
    private sealed record Num(double V) : Node;
    private sealed record X : Node;
    private sealed record Neg(Node A) : Node;
    private sealed record Bin(char Op, Node A, Node B) : Node;

    private readonly Node _root;
    public string Text { get; }

    public ScalingExpr(string text)
    {
        Text = text;
        int pos = 0;
        _root = Sum(text, ref pos);
        Skip(text, ref pos);
        if (pos != text.Length) throw new FormatException($"Unexpected '{text[pos..]}' in scaling \"{text}\"");
    }

    public double Eval(double x) => Eval(_root, x);

    private static double Eval(Node n, double x) => n switch
    {
        Num v => v.V,
        X => x,
        Neg a => -Eval(a.A, x),
        Bin b => b.Op switch
        {
            '+' => Eval(b.A, x) + Eval(b.B, x),
            '-' => Eval(b.A, x) - Eval(b.B, x),
            '*' => Eval(b.A, x) * Eval(b.B, x),
            '%' => Eval(b.A, x) % Eval(b.B, x),
            _ => Eval(b.A, x) / Eval(b.B, x),
        },
        _ => throw new InvalidOperationException(),
    };

    private static void Skip(string t, ref int p)
    {
        while (p < t.Length && char.IsWhiteSpace(t[p])) p++;
    }

    private static Node Sum(string t, ref int p)
    {
        var v = Product(t, ref p);
        while (true)
        {
            Skip(t, ref p);
            if (p < t.Length && (t[p] == '+' || t[p] == '-')) { char op = t[p++]; v = new Bin(op, v, Product(t, ref p)); }
            else return v;
        }
    }

    private static Node Product(string t, ref int p)
    {
        var v = Unary(t, ref p);
        while (true)
        {
            Skip(t, ref p);
            if (p < t.Length && (t[p] == '*' || t[p] == '/' || t[p] == '%')) { char op = t[p++]; v = new Bin(op, v, Unary(t, ref p)); }
            else return v;
        }
    }

    private static Node Unary(string t, ref int p)
    {
        Skip(t, ref p);
        if (p < t.Length && t[p] == '-') { p++; return new Neg(Unary(t, ref p)); }
        if (p < t.Length && t[p] == '+') { p++; return Unary(t, ref p); }
        return Atom(t, ref p);
    }

    private static Node Atom(string t, ref int p)
    {
        Skip(t, ref p);
        if (p >= t.Length) throw new FormatException($"Ends too early in scaling \"{t}\"");
        char c = t[p];
        if (c == '(')
        {
            p++;
            var v = Sum(t, ref p);
            Skip(t, ref p);
            if (p >= t.Length || t[p] != ')') throw new FormatException($"Missing ) in scaling \"{t}\"");
            p++;
            return v;
        }
        if (c == 'x' || c == 'X') { p++; return new X(); }
        if (char.IsDigit(c) || c == '.')
        {
            int s = p;
            while (p < t.Length && (char.IsDigit(t[p]) || t[p] == '.')) p++;
            if (p < t.Length && (t[p] == 'e' || t[p] == 'E'))
            {
                int q = p + 1;
                if (q < t.Length && (t[q] == '+' || t[q] == '-')) q++;
                if (q < t.Length && char.IsDigit(t[q])) { p = q; while (p < t.Length && char.IsDigit(t[p])) p++; }
            }
            if (!double.TryParse(t[s..p], NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                throw new FormatException($"Bad number \"{t[s..p]}\" in scaling \"{t}\"");
            return new Num(n);
        }
        throw new FormatException($"Unexpected '{c}' in scaling \"{t}\"");
    }
}
