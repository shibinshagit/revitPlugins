using System.Globalization;
using System.Numerics;

namespace UQ.Core;

/// <summary>Number rounding and formatting that matches Python's round() and f"{x:.nf}" exactly
/// (round half to even on the exact binary value), so files equal the toolkit's byte for byte.</summary>
public static class Py
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Fmt(double x, int digits)
    {
        if (double.IsNaN(x) || double.IsInfinity(x)) throw new ArgumentException("not a finite number");
        bool neg = x < 0 || (x == 0 && double.IsNegative(x));
        string exact = Math.Abs(x).ToString("F400", Inv);
        int dot = exact.IndexOf('.');
        string whole = exact[..dot], frac = exact[(dot + 1)..];
        string kept = frac[..digits], rest = frac[digits..];
        var n = BigInteger.Parse(whole + kept, Inv);
        if (rest.Length > 0)
        {
            int first = rest[0] - '0';
            bool tail = rest.AsSpan(1).IndexOfAnyExcept('0') >= 0;
            if (first > 5 || (first == 5 && (tail || !n.IsEven))) n += 1;
        }
        string s = n.ToString(Inv).PadLeft(digits + 1, '0');
        string body = digits == 0 ? s : s[..^digits] + "." + s[^digits..];
        return (neg ? "-" : "") + body;
    }

    public static double Round(double x, int digits) => double.Parse(Fmt(x, digits), Inv);

    public static double Radians(double deg) => deg * (Math.PI / 180.0);
}
