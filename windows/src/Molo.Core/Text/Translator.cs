using System.Globalization;
using System.Text.Json;

namespace Molo.Text;

// The catalogs Linux uses (src/i18n/<code>.json): English text to the
// translation, or to its plural forms by CLDR category. English first, then the
// base language, then the regional one over it, so a missing string falls back
// toward English one step at a time.
public sealed class Translator {
    readonly Dictionary<string, (JsonElement Value, string Language)> strings = [];

    public string Language { get; }

    public static Translator English { get; } = new("en", []);
    public static Translator Current { get; set; } = English;

    public Translator(string language, IEnumerable<string> directories) {
        Language = language;
        var codes = new List<string> { "en", language.Split('-')[0], language }.Distinct().ToList();
        foreach (var code in codes)
            foreach (var directory in directories) {
                var path = Path.Combine(directory, code + ".json");
                if (!File.Exists(path))
                    continue;
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var entry in document.RootElement.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.Object
                        || (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { Length: > 0 }))
                        strings[entry.Name] = (entry.Value.Clone(), code);
            }
    }

    // Windows' display language as the catalogs name it: cs, pt-BR, zh-CN.
    public static string LanguageOf(CultureInfo culture) {
        var name = culture.Name;
        return name.Length == 0 ? "en" : name.StartsWith("zh", StringComparison.Ordinal) || name.StartsWith("pt-BR", StringComparison.Ordinal) || name.StartsWith("es-MX", StringComparison.Ordinal)
            ? name[..Math.Min(5, name.Length)] : culture.TwoLetterISOLanguageName;
    }

    public string this[string source] => Get(source, -1);

    // %Ln is the count, the rest are %1, %2 as Qt has them.
    public string Get(string source, long count, params object[] args) {
        var text = source;
        if (strings.TryGetValue(source, out var found)) {
            if (found.Value.ValueKind == JsonValueKind.String)
                text = found.Value.GetString()!;
            else if (found.Value.TryGetProperty(count < 0 ? "other" : PluralCategory(found.Language, count), out var form) && form.GetString() is { Length: > 0 } f)
                text = f;
            else if (found.Value.TryGetProperty("other", out var other))
                text = other.GetString() ?? source;
        }
        if (count >= 0)
            text = text.Replace("%Ln", count.ToString("N0", CultureInfo.CurrentCulture));
        return Arg(text, args);
    }

    public string Format(string source, params object[] args) => Get(source, -1, args);

    // Each %n once, in one pass, so an argument that has "%2" in it stays as it is.
    static string Arg(string text, object[] args) {
        if (args.Length == 0)
            return text;
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < text.Length; i++) {
            if (text[i] == '%' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])) {
                var n = text[i + 1] - '0';
                if (n >= 1 && n <= args.Length) {
                    result.Append(args[n - 1]);
                    i++;
                    continue;
                }
            }
            result.Append(text[i]);
        }
        return result.ToString();
    }

    // The same rules as Linux has, for whole counts.
    public static string PluralCategory(string code, long count) {
        long n = Math.Abs(count), n10 = n % 10, n100 = n % 100;
        var millions = n != 0 && n % 1000000 == 0;
        var teens = n100 >= 12 && n100 <= 14;
        bool In(params string[] codes) => codes.Contains(code);
        if (In("ja", "ko", "zh-CN", "zh-TW", "th", "vi", "id", "ms")) return "other";
        if (In("hi", "bn", "fa", "si")) return n <= 1 ? "one" : "other";
        if (In("fr", "pt-BR")) return n <= 1 ? "one" : millions ? "many" : "other";
        if (In("ca", "es-MX", "it", "pt")) return n == 1 ? "one" : millions ? "many" : "other";
        if (code == "fil") return n10 is 4 or 6 or 9 ? "other" : "one";
        if (code == "is") return n10 == 1 && n100 != 11 ? "one" : "other";
        if (In("cs", "sk")) return n == 1 ? "one" : n >= 2 && n <= 4 ? "few" : "other";
        if (code == "pl") return n == 1 ? "one" : n10 >= 2 && n10 <= 4 && !teens ? "few" : "many";
        if (In("ru", "uk")) return n10 == 1 && n100 != 11 ? "one" : n10 >= 2 && n10 <= 4 && !teens ? "few" : "many";
        if (In("hr", "sr")) return n10 == 1 && n100 != 11 ? "one" : n10 >= 2 && n10 <= 4 && !teens ? "few" : "other";
        if (code == "sl") return n100 == 1 ? "one" : n100 == 2 ? "two" : n100 >= 3 && n100 <= 4 ? "few" : "other";
        if (code == "lt") return n100 >= 11 && n100 <= 19 ? "other" : n10 == 1 ? "one" : n10 >= 2 ? "few" : "other";
        if (code == "lv") return n10 == 0 || (n100 >= 11 && n100 <= 19) ? "zero" : n10 == 1 ? "one" : "other";
        if (code == "ro") return n == 1 ? "one" : n == 0 || (n100 >= 1 && n100 <= 19) ? "few" : "other";
        if (code == "ar") {
            if (n <= 2) return n == 0 ? "zero" : n == 1 ? "one" : "two";
            return n100 >= 3 && n100 <= 10 ? "few" : n100 >= 11 ? "many" : "other";
        }
        if (code == "he") return n == 1 ? "one" : n == 2 ? "two" : "other";
        if (code == "ga") return n == 1 ? "one" : n == 2 ? "two" : n >= 3 && n <= 6 ? "few" : n >= 7 && n <= 10 ? "many" : "other";
        return n == 1 ? "one" : "other";
    }
}

public static class Tr {
    public static string T(string source) => Translator.Current[source];
    public static string T(string source, params object[] args) => Translator.Current.Format(source, args);
    public static string N(string source, long count, params object[] args) => Translator.Current.Get(source, count, args);
}
