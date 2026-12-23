using System.Globalization;

namespace RayTuned.Core;

/// <summary>A channel worked out from others, added to every log that has what it needs.</summary>
public sealed record MathChannel(string Name, string Unit, string Formula);

/// <summary>
/// The formula behind a math channel. Numbers, + - * / ^, brackets, comparisons, and a few functions. A channel is written by its
/// role (rpm, boost, afr…) or by its full name in square brackets, like [Engine Speed].
/// </summary>
public sealed class MathFormula
{
    /// <summary>Roles a formula can use by name, with the unit they're in.</summary>
    public static readonly (string Name, string Role, string Unit)[] Names =
    {
        ("rpm", "rpm", "rpm"), ("boost", "boost", "psi"), ("targetboost", "targetBoost", "psi"), ("map", "map", "psi absolute"), ("load", "load", "g/rev"), ("maf", "maf", "g/s"), ("mafv", "mafv", "V"),
        ("afr", "afrRatio", "AFR"), ("lambda", "afr", "lambda"), ("targetlambda", "cmdAfr", "lambda"), ("stft", "stft", "%"), ("ltft", "ltft", "%"), ("timing", "timing", "°"), ("fbkc", "fbkc", "°"), ("flkc", "flkc", "°"),
        ("dam", "dam", ""), ("throttle", "throttle", "%"), ("pedal", "pedal", "%"), ("speed", "speed", "mph"), ("wgdc", "wgdc", "%"), ("coolant", "coolant", "°F"), ("iat", "iat", "°F"), ("oil", "oil", "°F"), ("rail", "rail", "psi"), ("baro", "baro", "psi"),
        ("incam", "inCam", "°"), ("incamtarget", "inCamTarget", "°"), ("excam", "exCam", "°"), ("excamtarget", "exCamTarget", "°"), ("railtarget", "railTarget", "psi"), ("targettorque", "targetTorque", "ft-lb"),
    };

    public const string Functions = "abs(x), min(a, b), max(a, b), sqrt(x), round(x), rate(x) for the change per second, avg(x, seconds), if(test, a, b)";

    private readonly Node _root;
    private MathFormula(Node root) => _root = root;

    /// <summary>Reads a formula. Throws <see cref="FormatException"/> with a plain reason if it doesn't make sense.</summary>
    public static MathFormula Parse(string text)
    {
        var p = new Parser(text);
        var n = p.Comparison();
        p.End();
        return new(n);
    }

    /// <summary>The channel's value at every row (NaN where something it needs is missing), or null if the log doesn't have a channel it uses.</summary>
    public double[]? Evaluate(LoggedData log) => _root.Eval(log);

    private abstract class Node { public abstract double[]? Eval(LoggedData d); }
    private sealed class Const(double v) : Node { public override double[] Eval(LoggedData d) { var a = new double[d.RowCount]; Array.Fill(a, v); return a; } }
    private sealed class Role(string role) : Node { public override double[]? Eval(LoggedData d) => d.Has(role) ? Hold(Enumerable.Range(0, d.RowCount).Select(r => d.Get(role, r) ?? double.NaN).ToArray(), d) : null; }
    private sealed class Named(string name) : Node
    {
        public override double[]? Eval(LoggedData d)
        {
            for (int c = 1; c < d.ColCount; c++)
                if (d.Headers[c].Equals(name, StringComparison.OrdinalIgnoreCase) || Channels.SplitHeader(d.Headers[c]).Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return Hold((double[])d.Column(c).Clone(), d);
            return null;
        }
    }

    /// <summary>Channels aren't all read in the same sample. A gap of up to half a second takes the last value, so two of them can be combined.</summary>
    private static double[] Hold(double[] v, LoggedData d)
    {
        int last = -1;
        for (int i = 0; i < v.Length; i++)
            if (double.IsFinite(v[i])) last = i;
            else if (last >= 0 && d.TimeS[i] - d.TimeS[last] <= 0.5) v[i] = v[last];
        return v;
    }

    private sealed class Each(Func<double[], double> f, params Node[] args) : Node
    {
        public override double[]? Eval(LoggedData d)
        {
            var a = args.Select(x => x.Eval(d)).ToArray();
            if (a.Any(x => x == null)) return null;
            var r = new double[d.RowCount];
            var one = new double[a.Length];
            for (int i = 0; i < r.Length; i++) { for (int k = 0; k < a.Length; k++) one[k] = a[k]![i]; double v = f(one); r[i] = double.IsFinite(v) ? v : double.NaN; }
            return r;
        }
    }

    private sealed class Rate(Node x) : Node
    {
        public override double[]? Eval(LoggedData d)
        {
            if (x.Eval(d) is not { } v) return null;
            var r = new double[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                // Across about a fifth of a second: one sample to the next is mostly the sensor's own steps.
                int a = i, b = i;
                while (a > 0 && d.TimeS[i] - d.TimeS[a] < 0.1) a--;
                while (b < v.Length - 1 && d.TimeS[b] - d.TimeS[i] < 0.1) b++;
                double dt = d.TimeS[b] - d.TimeS[a];
                r[i] = dt > 0 ? (v[b] - v[a]) / dt : double.NaN;
            }
            return r;
        }
    }

    private sealed class Avg(Node x, double seconds) : Node
    {
        public override double[]? Eval(LoggedData d)
        {
            if (x.Eval(d) is not { } v) return null;
            var r = new double[v.Length];
            double sum = 0; int n = 0, a = 0, b = 0;
            for (int i = 0; i < v.Length; i++)
            {
                for (; b < v.Length && d.TimeS[b] <= d.TimeS[i] + seconds / 2; b++) if (double.IsFinite(v[b])) { sum += v[b]; n++; }
                for (; a < b && d.TimeS[a] < d.TimeS[i] - seconds / 2; a++) if (double.IsFinite(v[a])) { sum -= v[a]; n--; }
                r[i] = n > 0 ? sum / n : double.NaN;
            }
            return r;
        }
    }

    private sealed class Parser(string s)
    {
        private int _i, _depth;

        private char Peek { get { while (_i < s.Length && char.IsWhiteSpace(s[_i])) _i++; return _i < s.Length ? s[_i] : '\0'; } }
        private bool Take(char c) { if (Peek != c) return false; _i++; return true; }
        private void Need(char c) { if (!Take(c)) throw new FormatException(Peek == '\0' ? $"It ends before a \"{c}\"." : $"There should be a \"{c}\" before \"{s[_i..Math.Min(s.Length, _i + 12)]}\"."); }

        public void End() { if (Peek != '\0') throw new FormatException($"RayTuned can't read \"{s[_i..Math.Min(s.Length, _i + 16)]}\"."); }

        public Node Comparison()
        {
            if (++_depth > 60) throw new FormatException("There are too many brackets inside each other.");
            var a = Sum();
            char c = Peek;
            if (c is '<' or '>' or '=')
            {
                _i++;
                bool eq = Take('=') || c == '=';
                var b = Sum();
                a = c switch { '<' when eq => new Each(v => Bool(v, v[0] <= v[1]), a, b), '<' => new Each(v => Bool(v, v[0] < v[1]), a, b), '>' when eq => new Each(v => Bool(v, v[0] >= v[1]), a, b), '>' => new Each(v => Bool(v, v[0] > v[1]), a, b), _ => new Each(v => Bool(v, Math.Abs(v[0] - v[1]) < 1e-9), a, b) };
            }
            _depth--;
            return a;
        }

        private static double Bool(double[] v, bool b) => v.All(double.IsFinite) ? b ? 1 : 0 : double.NaN;

        private Node Sum()
        {
            var a = Product();
            while (true)
                if (Take('+')) { var b = Product(); a = new Each(v => v[0] + v[1], a, b); }
                else if (Take('-') || Take('−')) { var b = Product(); a = new Each(v => v[0] - v[1], a, b); }
                else return a;
        }

        private Node Product()
        {
            var a = Unary();
            while (true)
                if (Take('*') || Take('×')) { var b = Unary(); a = new Each(v => v[0] * v[1], a, b); }
                else if (Take('/') || Take('÷')) { var b = Unary(); a = new Each(v => v[0] / v[1], a, b); }
                else return a;
        }

        private Node Unary()
        {
            if (++_depth > 60) throw new FormatException("There are too many signs or brackets in a row.");
            Node n;
            if (Take('-') || Take('−')) n = new Each(v => -v[0], Unary());
            else
            {
                n = Atom();
                if (Take('^')) n = new Each(v => Math.Pow(v[0], v[1]), n, Unary());
            }
            _depth--;
            return n;
        }

        private Node Atom()
        {
            char c = Peek;
            if (Take('(')) { var n = Comparison(); Need(')'); return n; }
            if (Take('['))
            {
                int end = s.IndexOf(']', _i);
                if (end < 0) throw new FormatException("A \"[\" is never closed.");
                var name = s[_i..end].Trim();
                _i = end + 1;
                return name.Length > 0 ? new Named(name) : throw new FormatException("There's no channel name between the square brackets.");
            }
            if (char.IsDigit(c) || c == '.')
            {
                int a = _i;
                while (_i < s.Length && (char.IsDigit(s[_i]) || s[_i] == '.')) _i++;
                return double.TryParse(s[a.._i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? new Const(v) : throw new FormatException($"\"{s[a.._i]}\" isn't a number.");
            }
            if (!char.IsLetter(c)) throw new FormatException(c == '\0' ? "Something is missing at the end." : $"RayTuned can't read \"{s[_i..Math.Min(s.Length, _i + 16)]}\".");
            int st = _i;
            while (_i < s.Length && (char.IsLetterOrDigit(s[_i]) || s[_i] == '_')) _i++;
            var word = s[st.._i];
            var w = word.ToLowerInvariant();
            if (Peek == '(')
            {
                _i++;
                var args = new List<Node> { Comparison() };
                int second = _i;
                while (Take(',')) { second = _i; args.Add(Comparison()); }
                int close = _i;
                Need(')');
                void Count(int n) { if (args.Count != n) throw new FormatException($"{w}() takes {n} value{(n == 1 ? "" : "s")}."); }
                switch (w)
                {
                    case "abs": Count(1); return new Each(v => Math.Abs(v[0]), args[0]);
                    case "sqrt": Count(1); return new Each(v => Math.Sqrt(v[0]), args[0]);
                    case "round": Count(1); return new Each(v => Math.Round(v[0]), args[0]);
                    case "min": Count(2); return new Each(v => Math.Min(v[0], v[1]), args.ToArray());
                    case "max": Count(2); return new Each(v => Math.Max(v[0], v[1]), args.ToArray());
                    case "if": Count(3); return new Each(v => double.IsNaN(v[0]) ? double.NaN : v[0] != 0 ? v[1] : v[2], args.ToArray());
                    case "rate": Count(1); return new Rate(args[0]);
                    case "avg":
                        Count(2);
                        return double.TryParse(s[second..close], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) && sec is > 0 and <= 60 ? new Avg(args[0], sec) : throw new FormatException("avg() needs a number of seconds up to 60, like avg(boost, 0.5).");
                    default: throw new FormatException($"There's no function called \"{word}\". RayTuned knows {Functions}.");
                }
            }
            foreach (var n in Names) if (n.Name == w) return new Role(n.Role);
            throw new FormatException($"There's no channel called \"{word}\". Put a channel's full name in square brackets, like [Engine Speed].");
        }
    }
}
