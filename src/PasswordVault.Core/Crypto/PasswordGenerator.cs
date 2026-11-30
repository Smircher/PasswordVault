using System.Security.Cryptography;
using System.Text;

namespace PasswordVault.Core.Crypto;

public sealed record GeneratorOptions(
    int Length = 20, bool Upper = true, bool Lower = true, bool Digits = true, bool Symbols = true,
    bool AvoidAmbiguous = false);

public static class PasswordGenerator
{
    private const string UpperChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string LowerChars = "abcdefghijklmnopqrstuvwxyz";
    private const string DigitChars = "0123456789";
    private const string SymbolChars = "!@#$%^&*()-_=+[]{};:,.?/~";
    private const string Ambiguous = "Il1O0o";

    /// <summary>Uniformly random password with at least one character from every selected class.</summary>
    public static string Generate(GeneratorOptions o)
    {
        var classes = new List<string>();
        if (o.Upper) classes.Add(UpperChars);
        if (o.Lower) classes.Add(LowerChars);
        if (o.Digits) classes.Add(DigitChars);
        if (o.Symbols) classes.Add(SymbolChars);
        if (classes.Count == 0) throw new ArgumentException("Select at least one character class.");
        if (o.AvoidAmbiguous)
            classes = classes.Select(c => new string(c.Where(ch => !Ambiguous.Contains(ch)).ToArray())).ToList();
        if (o.Length < classes.Count || o.Length > 1024)
            throw new ArgumentOutOfRangeException(nameof(o), "Length is out of range.");

        var all = string.Concat(classes);
        var chars = new char[o.Length];
        for (var i = 0; i < classes.Count; i++)
            chars[i] = Pick(classes[i]);
        for (var i = classes.Count; i < chars.Length; i++)
            chars[i] = Pick(all);

        // Fisher–Yates so the guaranteed characters are not always at the start.
        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        var result = new string(chars);
        Array.Clear(chars);
        return result;
    }

    /// <summary>Entropy in bits assuming the attacker knows the options used.</summary>
    public static double EntropyBits(GeneratorOptions o)
    {
        var pool = new StringBuilder();
        if (o.Upper) pool.Append(UpperChars);
        if (o.Lower) pool.Append(LowerChars);
        if (o.Digits) pool.Append(DigitChars);
        if (o.Symbols) pool.Append(SymbolChars);
        var size = o.AvoidAmbiguous ? pool.ToString().Count(c => !Ambiguous.Contains(c)) : pool.Length;
        return size == 0 ? 0 : o.Length * Math.Log2(size);
    }

    private static char Pick(string set) => set[RandomNumberGenerator.GetInt32(set.Length)];
}
