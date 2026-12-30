using System.Text;

namespace Jellyfin.Plugin.PinyinSearch;

/// <summary>
/// Converts Japanese Hiragana, Katakana, and halfwidth Katakana into searchable Romaji tokens.
/// Supports Hepburn + Kunrei/IME variants, prolonged sound marks (ー both shortened and doubled),
/// sokuon (っ/ッ), extended Katakana digraphs (ヴァ/ファ/ティ/ディ/シェ/チェ/ジェ/ツォ/ウィ etc.),
/// iteration marks (ゝ/ゞ/ヽ/ヾ), and Hiragana/Katakana script-boundary word segmentation.
/// </summary>
public static class KanaConverter
{
    private const int MaxTokensPerText = 48;

    // 2-character digraph table (normalized to Hiragana + ゔ).
    private static readonly Dictionary<string, (string Hepburn, string Kunrei)> Digraphs = new(StringComparer.Ordinal)
    {
        // Standard yoon
        ["きゃ"] = ("kya", "kya"), ["きゅ"] = ("kyu", "kyu"), ["きょ"] = ("kyo", "kyo"),
        ["しゃ"] = ("sha", "sya"), ["しゅ"] = ("shu", "syu"), ["しょ"] = ("sho", "syo"),
        ["ちゃ"] = ("cha", "tya"), ["ちゅ"] = ("chu", "tyu"), ["ちょ"] = ("cho", "tyo"),
        ["にゃ"] = ("nya", "nya"), ["にゅ"] = ("nyu", "nyu"), ["にょ"] = ("nyo", "nyo"),
        ["ひゃ"] = ("hya", "hya"), ["ひゅ"] = ("hyu", "hyu"), ["ひょ"] = ("hyo", "hyo"),
        ["みゃ"] = ("mya", "mya"), ["みゅ"] = ("myu", "myu"), ["みょ"] = ("myo", "myo"),
        ["りゃ"] = ("rya", "rya"), ["りゅ"] = ("ryu", "ryu"), ["りょ"] = ("ryo", "ryo"),
        ["ぎゃ"] = ("gya", "gya"), ["ぎゅ"] = ("gyu", "gyu"), ["ぎょ"] = ("gyo", "gyo"),
        ["じゃ"] = ("ja", "zya"),  ["じゅ"] = ("ju", "zyu"),  ["じょ"] = ("jo", "zyo"),
        ["ぢゃ"] = ("ja", "dya"),  ["ぢゅ"] = ("ju", "dyu"),  ["ぢょ"] = ("jo", "dyo"),
        ["びゃ"] = ("bya", "bya"), ["びゅ"] = ("byu", "byu"), ["びょ"] = ("byo", "byo"),
        ["ぴゃ"] = ("pya", "pya"), ["ぴゅ"] = ("pyu", "pyu"), ["ぴょ"] = ("pyo", "pyo"),

        // Extended Katakana / loanword digraphs
        ["ゔぁ"] = ("va", "va"),   ["ゔぃ"] = ("vi", "vi"),   ["ゔぇ"] = ("ve", "ve"),   ["ゔぉ"] = ("vo", "vo"),
        ["ゔゃ"] = ("vya", "vya"), ["ゔゅ"] = ("vyu", "vyu"), ["ゔょ"] = ("vyo", "vyo"),
        ["ふぁ"] = ("fa", "fa"),   ["ふぃ"] = ("fi", "fi"),   ["ふぇ"] = ("fe", "fe"),   ["ふぉ"] = ("fo", "fo"),
        ["ふゃ"] = ("fya", "fya"), ["ふゅ"] = ("fyu", "fyu"), ["ふょ"] = ("fyo", "fyo"),
        ["てぃ"] = ("ti", "ti"),   ["でぃ"] = ("di", "di"),   ["とぅ"] = ("tu", "tu"),   ["どぅ"] = ("du", "du"),
        ["てゅ"] = ("tyu", "tyu"), ["でゅ"] = ("dyu", "dyu"),
        ["うぃ"] = ("wi", "wi"),   ["うぇ"] = ("we", "we"),   ["うぉ"] = ("wo", "wo"),
        ["しぇ"] = ("she", "sye"), ["じぇ"] = ("je", "zye"),  ["ちぇ"] = ("che", "tye"),
        ["つぁ"] = ("tsa", "tsa"), ["つぃ"] = ("tsi", "tsi"), ["つぇ"] = ("tse", "tse"), ["つぉ"] = ("tso", "tso"),
        ["つゅ"] = ("tsyu", "tsyu"),
        ["いぇ"] = ("ye", "ye"),   ["きぇ"] = ("kye", "kye"), ["にぇ"] = ("nye", "nye"), ["ひぇ"] = ("hye", "hye"),
        ["ぢぇ"] = ("je", "dye"),
        ["くぁ"] = ("kwa", "kwa"), ["くぃ"] = ("kwi", "kwi"), ["くぇ"] = ("kwe", "kwe"), ["くぉ"] = ("kwo", "kwo"),
        ["ぐぁ"] = ("gwa", "gwa"), ["ぐぃ"] = ("gwi", "gwi"), ["ぐぇ"] = ("gwe", "gwe"), ["ぐぉ"] = ("gwo", "gwo"),
        ["すぃ"] = ("si", "si"),   ["ずぃ"] = ("zi", "zi"),
    };

    // 1-character monograph table (normalized to Hiragana + ゔ).
    private static readonly Dictionary<char, (string Hepburn, string Kunrei)> Monographs = new()
    {
        ['あ'] = ("a", "a"),     ['い'] = ("i", "i"),     ['う'] = ("u", "u"),     ['え'] = ("e", "e"),     ['お'] = ("o", "o"),
        ['か'] = ("ka", "ka"),   ['き'] = ("ki", "ki"),   ['く'] = ("ku", "ku"),   ['け'] = ("ke", "ke"),   ['こ'] = ("ko", "ko"),
        ['さ'] = ("sa", "sa"),   ['し'] = ("shi", "si"),  ['す'] = ("su", "su"),   ['せ'] = ("se", "se"),   ['そ'] = ("so", "so"),
        ['た'] = ("ta", "ta"),   ['ち'] = ("chi", "ti"),  ['つ'] = ("tsu", "tu"),  ['て'] = ("te", "te"),   ['と'] = ("to", "to"),
        ['な'] = ("na", "na"),   ['に'] = ("ni", "ni"),   ['ぬ'] = ("nu", "nu"),   ['ね'] = ("ne", "ne"),   ['の'] = ("no", "no"),
        ['は'] = ("ha", "ha"),   ['ひ'] = ("hi", "hi"),   ['ふ'] = ("fu", "hu"),   ['へ'] = ("he", "he"),   ['ほ'] = ("ho", "ho"),
        ['ま'] = ("ma", "ma"),   ['み'] = ("mi", "mi"),   ['む'] = ("mu", "mu"),   ['め'] = ("me", "me"),   ['も'] = ("mo", "mo"),
        ['や'] = ("ya", "ya"),   ['ゆ'] = ("yu", "yu"),   ['よ'] = ("yo", "yo"),
        ['ら'] = ("ra", "ra"),   ['り'] = ("ri", "ri"),   ['る'] = ("ru", "ru"),   ['れ'] = ("re", "re"),   ['ろ'] = ("ro", "ro"),
        ['わ'] = ("wa", "wa"),   ['ゐ'] = ("wi", "wi"),   ['ゑ'] = ("we", "we"),   ['を'] = ("wo", "wo"),   ['ん'] = ("n", "n"),
        ['が'] = ("ga", "ga"),   ['ぎ'] = ("gi", "gi"),   ['ぐ'] = ("gu", "gu"),   ['げ'] = ("ge", "ge"),   ['ご'] = ("go", "go"),
        ['ざ'] = ("za", "za"),   ['じ'] = ("ji", "zi"),   ['ず'] = ("zu", "zu"),   ['ぜ'] = ("ze", "ze"),   ['ぞ'] = ("zo", "zo"),
        ['だ'] = ("da", "da"),   ['ぢ'] = ("ji", "di"),   ['づ'] = ("zu", "du"),   ['で'] = ("de", "de"),   ['ど'] = ("do", "do"),
        ['ば'] = ("ba", "ba"),   ['び'] = ("bi", "bi"),   ['ぶ'] = ("bu", "bu"),   ['べ'] = ("be", "be"),   ['ぼ'] = ("bo", "bo"),
        ['ぱ'] = ("pa", "pa"),   ['ぴ'] = ("pi", "pi"),   ['ぷ'] = ("pu", "pu"),   ['ぺ'] = ("pe", "pe"),   ['ぽ'] = ("po", "po"),
        ['ゔ'] = ("vu", "vu"),
        // Standalone small kana fallbacks
        ['ぁ'] = ("a", "a"),     ['ぃ'] = ("i", "i"),     ['ぅ'] = ("u", "u"),     ['ぇ'] = ("e", "e"),     ['ぉ'] = ("o", "o"),
        ['ゃ'] = ("ya", "ya"),   ['ゅ'] = ("yu", "yu"),   ['ょ'] = ("yo", "yo"),   ['ゎ'] = ("wa", "wa"),
        ['ゕ'] = ("ka", "ka"),   ['ゖ'] = ("ke", "ke"),
        // Archaic Katakana voiced wa-row
        ['ヷ'] = ("va", "va"),   ['ヸ'] = ("vi", "vi"),   ['ヹ'] = ("ve", "ve"),   ['ヺ'] = ("vo", "vo"),
    };

    // Common 2-3 kana Hiragana grammatical particles/auxiliaries excluded ONLY when extracted
    // as standalone segments from mixed Kanji+Kana titles (never excluded for pure-Kana titles).
    private static readonly HashSet<string> MixedTitleGrammaticalStopwords = new(StringComparer.Ordinal)
    {
        "から", "まで", "だけ", "より", "ほど", "など", "こと", "もの", "ため", "よう",
        "たち", "して", "した", "する", "ない", "ある", "いる", "なる", "れる", "られ",
        "って", "ても", "でも", "ので", "のに", "とは", "では", "には", "への", "へと",
        "です", "ます", "まだ", "もう", "その", "この", "あの", "どの", "それ", "これ",
        "あれ", "なり", "たく", "てい", "める", "なく", "なき", "との", "での", "らの",
        "にて",
    };

    // Halfwidth Katakana (U+FF66..U+FF9D) -> fullwidth Katakana.
    private static readonly char[] HalfwidthKatakanaMap =
    [
        'ヲ', 'ァ', 'ィ', 'ゥ', 'ェ', 'ォ', 'ャ', 'ュ', 'ョ', 'ッ',
        'ー', 'ア', 'イ', 'ウ', 'エ', 'オ', 'カ', 'キ', 'ク', 'ケ',
        'コ', 'サ', 'シ', 'ス', 'セ', 'ソ', 'タ', 'チ', 'ツ', 'テ',
        'ト', 'ナ', 'ニ', 'ヌ', 'ネ', 'ノ', 'ハ', 'ヒ', 'フ', 'ヘ',
        'ホ', 'マ', 'ミ', 'ム', 'メ', 'モ', 'ヤ', 'ユ', 'ヨ', 'ラ',
        'リ', 'ル', 'レ', 'ロ', 'ワ', 'ン',
    ];

    public static bool ContainsKana(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (IsKanaLetter(ch))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsHiragana(char ch)
    {
        return (ch >= '\u3041' && ch <= '\u3096') || ch is '\u309D' or '\u309E';
    }

    public static bool IsKatakana(char ch)
    {
        return (ch >= '\u30A1' && ch <= '\u30FA') || ch is '\u30FC' or '\u30FD' or '\u30FE';
    }

    public static bool IsHalfwidthKatakana(char ch)
    {
        return ch >= '\uFF66' && ch <= '\uFF9F';
    }

    /// <summary>
    /// Returns true for actual Hiragana/Katakana characters (excluding standalone prolonged sound mark 'ー'/'ｰ').
    /// </summary>
    public static bool IsKanaLetter(char ch)
    {
        return IsHiragana(ch)
            || (IsKatakana(ch) && ch != '\u30FC')
            || (IsHalfwidthKatakana(ch) && ch != '\uFF70' && ch != '\uFF9E' && ch != '\uFF9F');
    }

    /// <summary>
    /// Converts a single Kana string to its primary shortened Hepburn Romaji (useful for testing/inspection).
    /// </summary>
    public static string ToRomaji(string kana, bool lengthenChoonpu = false, bool kunrei = false)
    {
        if (string.IsNullOrWhiteSpace(kana))
        {
            return string.Empty;
        }

        string norm = NormalizeHalfwidthKatakana(kana.Normalize(NormalizationForm.FormC));
        return ConvertNormalizedKanaRun(ToHiraganaScript(norm), lengthenChoonpu, kunrei, vAsB: false, mBeforeLabial: false, woAsO: false, collapseLongVowel: false, tchForSokuonCh: false);
    }

    /// <summary>
    /// Extracts deduplicated lowercase Romaji search tokens from a title (pure Kana, Kana+ASCII/digits, or mixed Kanji+Kana).
    /// </summary>
    public static IReadOnlyList<string> ExtractTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !ContainsKana(text))
        {
            return Array.Empty<string>();
        }

        string normalized = NormalizeHalfwidthKatakana(text.Normalize(NormalizationForm.FormC));
        bool hasKanji = PinyinConverter.ContainsCjk(normalized);

        var tokens = new HashSet<string>(StringComparer.Ordinal);

        // 1. If the title has NO Kanji (pure Kana or Kana + ASCII/digits/symbols, e.g. "ドラゴンボール",
        //    "モブサイコ100", "ソードアート・オンライン", "らんま1/2"), index the full joined form first.
        if (!hasKanji)
        {
            AddJoinedMixedTokens(normalized, includeDigitsAndAscii: true, tokens);
            AddJoinedMixedTokens(normalized, includeDigitsAndAscii: false, tokens);
        }

        // 2. Extract contiguous Kana runs and also split on Hiragana <-> Katakana script boundaries
        //    so titles like "灼眼のシャナ" -> "shana", "ハウルの動く城" -> "hauru", "となりのトトロ" -> "totoro".
        var kanaRuns = ExtractKanaRuns(normalized);
        foreach (var run in kanaRuns)
        {
            AddKanaSegmentVariants(run, isMixedWithKanji: hasKanji, tokens);

            // Split on Hiragana <-> Katakana transitions inside the run
            var subRuns = SplitHiraganaKatakanaTransitions(run);
            if (subRuns.Count > 1)
            {
                foreach (var sub in subRuns)
                {
                    AddKanaSegmentVariants(sub, isMixedWithKanji: hasKanji, tokens);
                }
            }
        }

        // 3. For mixed Kanji+Kana titles with multiple Kana words separated by delimiters (e.g. "魔法少女まどか☆マギカ"),
        //    also index adjacent non-stopword Kana words joined together ("madokamagika").
        if (hasKanji && kanaRuns.Count >= 2)
        {
            var significant = new List<string>();
            foreach (var run in kanaRuns)
            {
                string hira = ToHiraganaScript(run);
                if (CountKanaLetters(hira) >= 2 && !MixedTitleGrammaticalStopwords.Contains(hira))
                {
                    significant.Add(hira);
                }
            }

            if (significant.Count >= 2)
            {
                string joined = string.Concat(significant);
                AddKanaSegmentVariants(joined, isMixedWithKanji: false, tokens);
            }
        }

        if (tokens.Count == 0)
        {
            return Array.Empty<string>();
        }

        return tokens.Count <= MaxTokensPerText
            ? tokens.ToArray()
            : tokens.Take(MaxTokensPerText).ToArray();
    }

    private static void AddJoinedMixedTokens(string text, bool includeDigitsAndAscii, HashSet<string> tokens)
    {
        var variants = new (bool Lengthen, bool Kunrei, bool VAsB, bool MLabial, bool WoAsO, bool Collapse, bool Tch, bool RomanAsDigit)[]
        {
            (false, false, false, false, false, false, false, true),  // Primary: shortened Hepburn + Roman->digit
            (false, false, false, false, false, false, false, false), // Shortened Hepburn + literal II/III/IV
            (true,  false, false, false, false, false, false, true),  // Lengthened ー (doragonbooru, soodoaatoonrain)
            (false, false, false, false, false, false, true,  true),  // Traditional Hepburn tch (botchi, matchi)
            (false, true,  false, false, false, false, false, true),  // Kunrei/IME (sintyan, tuki, botti)
            (false, false, true,  false, false, false, false, true),  // ヴ -> b (ebangerion, baioretto)
            (false, false, false, true,  false, false, false, true),  // ん before b/m/p -> m (guramburu, ramma)
            (false, false, false, false, true,  false, false, true),  // を -> o
            (false, false, false, false, false, true,  false, true),  // ou -> o / uu -> u (tokyo, yokoso)
        };

        foreach (var v in variants)
        {
            var sb = new StringBuilder(text.Length * 2);
            int i = 0;
            while (i < text.Length)
            {
                char ch = text[i];
                if (IsHiragana(ch) || IsKatakana(ch))
                {
                    int start = i;
                    i++;
                    while (i < text.Length && (IsHiragana(text[i]) || IsKatakana(text[i])))
                    {
                        i++;
                    }

                    string hira = ToHiraganaScript(text[start..i]);
                    sb.Append(ConvertNormalizedKanaRun(hira, v.Lengthen, v.Kunrei, v.VAsB, v.MLabial, v.WoAsO, v.Collapse, v.Tch));
                    continue;
                }

                if (includeDigitsAndAscii)
                {
                    if (ch == '×')
                    {
                        sb.Append('x');
                        i++;
                        continue;
                    }

                    if (TryMapRomanDigit(ch, out var digit, out var romanLiteral))
                    {
                        sb.Append(v.RomanAsDigit ? digit : romanLiteral);
                        i++;
                        continue;
                    }

                    char norm = ch >= '\uFF01' && ch <= '\uFF5E' ? (char)(ch - 0xFEE0) : ch;
                    if (char.IsAsciiLetter(norm))
                    {
                        var wordSb = new StringBuilder();
                        while (i < text.Length)
                        {
                            char nc = text[i] >= '\uFF01' && text[i] <= '\uFF5E' ? (char)(text[i] - 0xFEE0) : text[i];
                            if (!char.IsAsciiLetter(nc))
                            {
                                break;
                            }

                            wordSb.Append(char.ToLowerInvariant(nc));
                            i++;
                        }

                        string word = wordSb.ToString();
                        if (v.RomanAsDigit && word == "ii")
                        {
                            sb.Append('2');
                        }
                        else if (v.RomanAsDigit && word == "iii")
                        {
                            sb.Append('3');
                        }
                        else if (v.RomanAsDigit && word == "iv")
                        {
                            sb.Append('4');
                        }
                        else
                        {
                            sb.Append(word);
                        }

                        continue;
                    }

                    if (char.IsAsciiDigit(norm))
                    {
                        sb.Append(norm);
                    }
                }

                i++;
            }

            string candidate = sb.ToString();
            if (candidate.Length >= 2 && HasAsciiLetter(candidate))
            {
                tokens.Add(candidate);
            }
        }
    }

    private static void AddKanaSegmentVariants(string rawKana, bool isMixedWithKanji, HashSet<string> tokens)
    {
        string hira = ToHiraganaScript(rawKana);
        int letterCount = CountKanaLetters(hira);
        if (letterCount < 2)
        {
            return;
        }

        if (isMixedWithKanji && MixedTitleGrammaticalStopwords.Contains(hira))
        {
            return;
        }

        string primary = ConvertNormalizedKanaRun(hira, false, false, false, false, false, false, false);
        if (primary.Length < 3)
        {
            return;
        }

        tokens.Add(primary);

        // Only compute variant forms when the segment actually contains the relevant feature.
        if (hira.Contains('ー', StringComparison.Ordinal))
        {
            AddIfValid(ConvertNormalizedKanaRun(hira, true, false, false, false, false, false, false), tokens);
        }

        if (hira.Contains('っ', StringComparison.Ordinal))
        {
            string tchForm = ConvertNormalizedKanaRun(hira, false, false, false, false, false, false, true);
            if (tchForm != primary)
            {
                AddIfValid(tchForm, tokens);
            }
        }

        string kunrei = ConvertNormalizedKanaRun(hira, false, true, false, false, false, false, false);
        if (kunrei != primary)
        {
            AddIfValid(kunrei, tokens);
        }

        if (hira.Contains('ゔ', StringComparison.Ordinal))
        {
            AddIfValid(ConvertNormalizedKanaRun(hira, false, false, true, false, false, false, false), tokens);
            if (hira.Contains('ー', StringComparison.Ordinal))
            {
                AddIfValid(ConvertNormalizedKanaRun(hira, true, false, true, false, false, false, false), tokens);
            }
        }

        if (hira.Contains('ん', StringComparison.Ordinal))
        {
            string mForm = ConvertNormalizedKanaRun(hira, false, false, false, true, false, false, false);
            if (mForm != primary)
            {
                AddIfValid(mForm, tokens);
            }
        }

        if (hira.Contains('を', StringComparison.Ordinal))
        {
            AddIfValid(ConvertNormalizedKanaRun(hira, false, false, false, false, true, false, false), tokens);
        }

        string collapsed = ConvertNormalizedKanaRun(hira, false, false, false, false, false, true, false);
        if (collapsed != primary)
        {
            AddIfValid(collapsed, tokens);
        }
    }

    private static void AddIfValid(string token, HashSet<string> tokens)
    {
        if (token.Length >= 3 && HasAsciiLetter(token))
        {
            tokens.Add(token);
        }
    }

    private static List<string> ExtractKanaRuns(string text)
    {
        var runs = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            if (IsHiragana(text[i]) || IsKatakana(text[i]))
            {
                int start = i;
                i++;
                while (i < text.Length && (IsHiragana(text[i]) || IsKatakana(text[i])))
                {
                    i++;
                }

                runs.Add(text[start..i]);
            }
            else
            {
                i++;
            }
        }

        return runs;
    }

    private static List<string> SplitHiraganaKatakanaTransitions(string run)
    {
        var parts = new List<string>();
        if (run.Length == 0)
        {
            return parts;
        }

        int start = 0;
        bool currentIsKata = IsKatakana(run[0]) && run[0] != 'ー';
        for (int i = 1; i < run.Length; i++)
        {
            char ch = run[i];
            if (ch == 'ー')
            {
                continue;
            }

            bool isKata = IsKatakana(ch);
            if (isKata != currentIsKata)
            {
                parts.Add(run[start..i]);
                start = i;
                currentIsKata = isKata;
            }
        }

        parts.Add(run[start..]);
        return parts;
    }

    private static string ConvertNormalizedKanaRun(
        string hira,
        bool lengthenChoonpu,
        bool kunrei,
        bool vAsB,
        bool mBeforeLabial,
        bool woAsO,
        bool collapseLongVowel,
        bool tchForSokuonCh)
    {
        // Resolve iteration marks (ゝ/ゞ) first.
        string expanded = ExpandIterationMarks(hira);

        var sb = new StringBuilder(expanded.Length * 2);
        int i = 0;
        while (i < expanded.Length)
        {
            char ch = expanded[i];

            // Prolonged sound mark 'ー'
            if (ch == 'ー')
            {
                if (lengthenChoonpu && sb.Length > 0 && IsVowel(sb[^1]))
                {
                    sb.Append(sb[^1]);
                }

                i++;
                continue;
            }

            // Sokuon 'っ' (geminate consonant)
            if (ch == 'っ')
            {
                if (i + 1 < expanded.Length)
                {
                    string nextMora = PeekMoraRomaji(expanded, i + 1, kunrei, vAsB, woAsO);
                    if (nextMora.Length > 0 && !IsVowel(nextMora[0]) && nextMora[0] != 'n')
                    {
                        if (tchForSokuonCh && !kunrei && nextMora.StartsWith("ch", StringComparison.Ordinal))
                        {
                            sb.Append('t');
                        }
                        else
                        {
                            sb.Append(nextMora[0]);
                        }
                    }
                }

                i++;
                continue;
            }

            // Syllabic 'ん'
            if (ch == 'ん')
            {
                if (mBeforeLabial && i + 1 < expanded.Length)
                {
                    string nextMora = PeekMoraRomaji(expanded, i + 1, kunrei, vAsB, woAsO);
                    if (nextMora.Length > 0 && nextMora[0] is 'b' or 'm' or 'p')
                    {
                        sb.Append('m');
                        i++;
                        continue;
                    }
                }

                sb.Append('n');
                i++;
                continue;
            }

            // 2-character digraph check
            if (i + 1 < expanded.Length)
            {
                string pair = expanded.Substring(i, 2);
                if (Digraphs.TryGetValue(pair, out var dVal))
                {
                    string rom = kunrei ? dVal.Kunrei : dVal.Hepburn;
                    if (vAsB && rom.Length > 0 && rom[0] == 'v')
                    {
                        rom = "b" + rom[1..];
                    }

                    sb.Append(rom);
                    i += 2;
                    continue;
                }
            }

            // 1-character monograph
            if (Monographs.TryGetValue(ch, out var mVal))
            {
                string rom = ch == 'を' && woAsO ? "o" : (kunrei ? mVal.Kunrei : mVal.Hepburn);
                if (vAsB && rom.Length > 0 && rom[0] == 'v')
                {
                    rom = "b" + rom[1..];
                }

                sb.Append(rom);
            }

            i++;
        }

        string result = sb.ToString();
        if (collapseLongVowel)
        {
            result = result
                .Replace("ou", "o", StringComparison.Ordinal)
                .Replace("oo", "o", StringComparison.Ordinal)
                .Replace("uu", "u", StringComparison.Ordinal);
        }

        return result;
    }

    private static string PeekMoraRomaji(string hira, int index, bool kunrei, bool vAsB, bool woAsO)
    {
        if (index + 1 < hira.Length)
        {
            string pair = hira.Substring(index, 2);
            if (Digraphs.TryGetValue(pair, out var dVal))
            {
                string rom = kunrei ? dVal.Kunrei : dVal.Hepburn;
                return vAsB && rom.Length > 0 && rom[0] == 'v' ? "b" + rom[1..] : rom;
            }
        }

        char ch = hira[index];
        if (Monographs.TryGetValue(ch, out var mVal))
        {
            string rom = ch == 'を' && woAsO ? "o" : (kunrei ? mVal.Kunrei : mVal.Hepburn);
            return vAsB && rom.Length > 0 && rom[0] == 'v' ? "b" + rom[1..] : rom;
        }

        return string.Empty;
    }

    private static string ExpandIterationMarks(string hira)
    {
        if (!hira.Contains('ゝ', StringComparison.Ordinal) && !hira.Contains('ゞ', StringComparison.Ordinal))
        {
            return hira;
        }

        var sb = new StringBuilder(hira.Length);
        char prev = '\0';
        foreach (var ch in hira)
        {
            if (ch == 'ゝ' && prev != '\0')
            {
                sb.Append(prev);
            }
            else if (ch == 'ゞ' && prev != '\0')
            {
                char voiced = ApplyDakuten(prev);
                sb.Append(voiced);
                prev = voiced;
            }
            else
            {
                sb.Append(ch);
                prev = ch;
            }
        }

        return sb.ToString();
    }

    private static char ApplyDakuten(char hira)
    {
        return hira switch
        {
            'か' => 'が', 'き' => 'ぎ', 'く' => 'ぐ', 'け' => 'げ', 'こ' => 'ご',
            'さ' => 'ざ', 'し' => 'じ', 'す' => 'ず', 'せ' => 'ぜ', 'そ' => 'ぞ',
            'た' => 'だ', 'ち' => 'ぢ', 'つ' => 'づ', 'て' => 'で', 'と' => 'ど',
            'は' => 'ば', 'ひ' => 'び', 'ふ' => 'ぶ', 'へ' => 'べ', 'ほ' => 'ぼ',
            'う' => 'ゔ',
            _ => hira,
        };
    }

    private static string ToHiraganaScript(string kana)
    {
        var sb = new StringBuilder(kana.Length);
        foreach (var ch in kana)
        {
            if (ch >= '\u30A1' && ch <= '\u30F6')
            {
                sb.Append((char)(ch - 0x60));
            }
            else if (ch == '\u30FD')
            {
                sb.Append('ゝ');
            }
            else if (ch == '\u30FE')
            {
                sb.Append('ゞ');
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static string NormalizeHalfwidthKatakana(string text)
    {
        bool hasHalf = false;
        foreach (var ch in text)
        {
            if (IsHalfwidthKatakana(ch))
            {
                hasHalf = true;
                break;
            }
        }

        if (!hasHalf)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch >= '\uFF66' && ch <= '\uFF9D')
            {
                char full = HalfwidthKatakanaMap[ch - '\uFF66'];
                if (i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    if (next == '\uFF9E') // halfwidth dakuten ﾞ
                    {
                        char voiced = ApplyKatakanaDakuten(full);
                        if (voiced != full)
                        {
                            sb.Append(voiced);
                            i++;
                            continue;
                        }
                    }
                    else if (next == '\uFF9F') // halfwidth handakuten ﾟ
                    {
                        char semi = ApplyKatakanaHandakuten(full);
                        if (semi != full)
                        {
                            sb.Append(semi);
                            i++;
                            continue;
                        }
                    }
                }

                sb.Append(full);
            }
            else if (ch is '\uFF9E' or '\uFF9F')
            {
                // Stray halfwidth mark
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static char ApplyKatakanaDakuten(char kata)
    {
        return kata switch
        {
            'カ' => 'ガ', 'キ' => 'ギ', 'ク' => 'グ', 'ケ' => 'ゲ', 'コ' => 'ゴ',
            'サ' => 'ザ', 'シ' => 'ジ', 'ス' => 'ズ', 'セ' => 'ゼ', 'ソ' => 'ゾ',
            'タ' => 'ダ', 'チ' => 'ヂ', 'ツ' => 'ヅ', 'テ' => 'デ', 'ト' => 'ド',
            'ハ' => 'バ', 'ヒ' => 'ビ', 'フ' => 'ブ', 'ヘ' => 'ベ', 'ホ' => 'ボ',
            'ウ' => 'ヴ',
            _ => kata,
        };
    }

    private static char ApplyKatakanaHandakuten(char kata)
    {
        return kata switch
        {
            'ハ' => 'パ', 'ヒ' => 'ピ', 'フ' => 'プ', 'ヘ' => 'ペ', 'ホ' => 'ポ',
            _ => kata,
        };
    }

    private static int CountKanaLetters(string hira)
    {
        int count = 0;
        foreach (var ch in hira)
        {
            if (ch != 'ー')
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsVowel(char ch)
    {
        return ch is 'a' or 'e' or 'i' or 'o' or 'u';
    }

    private static bool HasAsciiLetter(string s)
    {
        foreach (var ch in s)
        {
            if (char.IsAsciiLetter(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMapRomanDigit(char ch, out string digit, out string roman)
    {
        switch (ch)
        {
            case '\u2160': case '\u2170': digit = "1"; roman = "i"; return true;
            case '\u2161': case '\u2171': digit = "2"; roman = "ii"; return true;
            case '\u2162': case '\u2172': digit = "3"; roman = "iii"; return true;
            case '\u2163': case '\u2173': digit = "4"; roman = "iv"; return true;
            case '\u2164': case '\u2174': digit = "5"; roman = "v"; return true;
            case '\u2165': case '\u2175': digit = "6"; roman = "vi"; return true;
            case '\u2166': case '\u2176': digit = "7"; roman = "vii"; return true;
            case '\u2167': case '\u2177': digit = "8"; roman = "viii"; return true;
            case '\u2168': case '\u2178': digit = "9"; roman = "ix"; return true;
            case '\u2169': case '\u2179': digit = "10"; roman = "x"; return true;
            default:
                digit = string.Empty;
                roman = string.Empty;
                return false;
        }
    }
}
