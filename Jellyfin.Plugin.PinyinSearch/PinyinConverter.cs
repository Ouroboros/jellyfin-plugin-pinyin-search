using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ToolGood.Words.Pinyin;

namespace Jellyfin.Plugin.PinyinSearch;

public sealed record PinyinTokens(
    string FullPinyin,
    string Initials,
    IReadOnlyList<string> AltFullPinyin,
    IReadOnlyList<string> AltInitials,
    IReadOnlyList<string> OriginalTokens);

public static partial class PinyinConverter
{
    private readonly record struct Syllable(string Text, bool IsCjk, string? AltText = null);

    static PinyinConverter()
    {
        // Warm up ToolGood.Words.Pinyin internal static dictionary inside thread-safe CLR cctor.
        _ = WordsHelper.GetPinyin("测试", " ");
    }

    // Curated cinema / drama / anime polyphone phrase fixes (Simplified + Traditional) applied BEFORE generic Pinyin.
    // Longer / more specific phrases MUST appear before shorter substrings (e.g. 英雄传说 before 英雄传).
    private static readonly (string Phrase, string PrimarySyllables, string? AltSyllables)[] PolyphonePhrases =
    [
        // 传说 vs 传 (zhuan)
        ("英雄传说", "ying xiong chuan shuo", null),
        ("英雄傳說", "ying xiong chuan shuo", null),
        ("传说", "chuan shuo", null),
        ("傳說", "chuan shuo", null),
        ("英雄传", "ying xiong zhuan", null),
        ("英雄傳", "ying xiong zhuan", null),
        ("奇侠传", "qi xia zhuan", null),
        ("奇俠傳", "qi xia zhuan", null),
        ("双龙传", "shuang long zhuan", null),
        ("雙龍傳", "shuang long zhuan", null),
        ("阿甘正传", "a gan zheng zhuan", null),
        ("阿甘正傳", "a gan zheng zhuan", null),
        ("甄嬛传", "zhen huan zhuan", null),
        ("甄嬛傳", "zhen huan zhuan", null),
        ("如懿传", "ru yi zhuan", null),
        ("如懿傳", "ru yi zhuan", null),
        ("芈月传", "mi yue zhuan", null),
        ("楚乔传", "chu qiao zhuan", null),
        ("楚喬傳", "chu qiao zhuan", null),
        ("水浒传", "shui hu zhuan", null),
        ("水滸傳", "shui hu zhuan", null),
        ("白蛇传", "bai she zhuan", null),
        ("白蛇傳", "bai she zhuan", null),
        ("封神传", "feng shen zhuan", null),
        ("封神傳", "feng shen zhuan", null),
        ("正传", "zheng zhuan", null),
        ("正傳", "zheng zhuan", null),
        ("外传", "wai zhuan", null),
        ("外傳", "wai zhuan", null),
        ("列传", "lie zhuan", null),
        ("列傳", "lie zhuan", null),
        ("别传", "bie zhuan", null),
        ("別傳", "bie zhuan", null),
        ("自传", "zi zhuan", null),
        ("自傳", "zi zhuan", null),
        ("前传", "qian zhuan", null),
        ("前傳", "qian zhuan", null),
        ("后传", "hou zhuan", null),
        ("後傳", "hou zhuan", null),

        // 朝 (zhao / chao)
        ("朝花夕誓", "zhao hua xi shi", null),
        ("朝花夕拾", "zhao hua xi shi", null),
        ("离别之朝", "li bie zhi zhao", null),
        ("離別之朝", "li bie zhi zhao", null),

        // 乐 (yue)
        ("爱乐之城", "ai yue zhi cheng", null),
        ("愛樂之城", "ai yue zhi cheng", null),
        ("爱乐", "ai yue", null),
        ("愛樂", "ai yue", null),
        ("音乐", "yin yue", null),
        ("音樂", "yin yue", null),
        ("交响乐", "jiao xiang yue", null),
        ("交響樂", "jiao xiang yue", null),

        // 地 / 了
        ("绝地逃亡", "jue di tao wang", null),
        ("絕地逃亡", "jue di tao wang", null),
        ("绝地", "jue di", null),
        ("絕地", "jue di", null),
        ("了不起", "liao bu qi", null),

        // 长 (chang)
        ("长江", "chang jiang", null),
        ("長江", "chang jiang", null),
        ("长城", "chang cheng", null),
        ("長城", "chang cheng", null),
        ("长安", "chang an", null),
        ("長安", "chang an", null),
        ("长恨", "chang hen", null),
        ("長恨", "chang hen", null),
        ("长津湖", "chang jin hu", null),
        ("長津湖", "chang jin hu", null),
        ("长相思", "chang xiang si", null),
        ("長相思", "chang xiang si", null),

        // 重 (zhong / chong)
        ("重案组", "zhong an zu", null),
        ("重案組", "zhong an zu", null),
        ("重案", "zhong an", null),
        ("重庆", "chong qing", null),
        ("重慶", "chong qing", null),

        // 差 / 行
        ("差婆", "chai po", null),
        ("使徒行者", "shi tu xing zhe", null),
        ("侠客行", "xia ke xing", null),
        ("俠客行", "xia ke xing", null),
        ("行运", "xing yun", null),
        ("行運", "xing yun", null),

        // Common dual-pronunciation words (primary + colloquial alt)
        ("哪吒", "ne zha", "na zha"),
        ("咖喱", "ga li", "ka li"),
        ("我是谁", "wo shi shei", "wo shi shui"),
        ("我是誰", "wo shi shei", "wo shi shui"),
        ("扎克", "zha ke", null),

        // 血 (xue)
        ("之血", "zhi xue", null),
        ("铁血", "tie xue", null),
        ("鐵血", "tie xue", null),
        ("碧血", "bi xue", null),
        ("鲜血", "xian xue", null),
        ("鮮血", "xian xue", null),
        ("血战", "xue zhan", null),
        ("血戰", "xue zhan", null),

        // 弹 (dan)
        ("绯弹", "fei dan", null),
        ("緋彈", "fei dan", null),
        ("子弹", "zi dan", null),
        ("子彈", "zi dan", null),
        ("炮弹", "pao dan", null),
        ("炮彈", "pao dan", null),

        // 曲 / 调
        ("神曲", "shen qu", null),
        ("狂想曲", "kuang xiang qu", null),
        ("谐谑曲", "xie xue qu", null),
        ("諧謔曲", "xie xue qu", null),
        ("咏叹调", "yong tan diao", null),
        ("詠歎調", "yong tan diao", null),

        // 少 / 将
        ("少林", "shao lin", null),
        ("少年", "shao nian", null),
        ("少女", "shao nv", null),
        ("大兵小将", "da bing xiao jiang", null),
        ("大兵小將", "da bing xiao jiang", null),
        ("天将雄师", "tian jiang xiong shi", null),
        ("天將雄師", "tian jiang xiong shi", null),

        // 藏 (cang / zang)
        ("藏龙", "cang long", null),
        ("藏龍", "cang long", null),
        ("藏地", "zang di", null),

        // ü words (explicitly keep v so both lv/lu work)
        ("绿皮书", "lv pi shu", null),
        ("綠皮書", "lv pi shu", null),
        ("侠侣", "xia lv", null),
        ("俠侶", "xia lv", null),
        ("旋律", "xuan lv", null),
    ];

    // Widely-known shorthand / alternate Chinese titles matched ONLY on full specific title substrings.
    private static readonly (string Substring, string[] AltInitials, string[] AltFullPinyin)[] CommonAliases =
    [
        ("胜者即是正义", ["lgh"], ["legalhigh"]),
        ("刀剑神域", ["sao"], ["swordartonline"]),
        ("我们仍未知道那天所看见的花的名字", ["wwhm"], ["anohana", "weiwenhuaming"]),
        ("黄子华栋笃笑", ["ddx"], ["dongduxiao"]),
        ("监狱兔", ["yyt"], ["yueyutu"]),
    ];

    [GeneratedRegex(@"[a-z0-9]+", RegexOptions.Compiled)]
    private static partial Regex AlnumRegex();

    public static bool ContainsCjk(string text)
    {
        foreach (var ch in text)
        {
            if (IsCjk(ch))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsCjk(char ch)
    {
        return (ch >= 0x4E00 && ch <= 0x9FFF)
            || (ch >= 0x3400 && ch <= 0x4DBF)
            || (ch >= 0xF900 && ch <= 0xFAFF);
    }

    public static bool IsNonLatinScript(char ch)
    {
        return IsCjk(ch)
            || (ch >= 0x3040 && ch <= 0x30FF) // Hiragana & Katakana
            || (ch >= 0xAC00 && ch <= 0xD7AF); // Hangul Syllables
    }

    /// <summary>
    /// Normalizes a user search query: maps fullwidth ASCII, multiplication sign '×' -> 'x',
    /// ü/Ü (and toned variants) -> 'v', Unicode Roman numerals Ⅰ-Ⅹ -> digits, and strips Latin diacritics.
    /// Returns an empty string if any CJK/Kana/Hangul character is present when <paramref name="rejectCjk"/> is true.
    /// </summary>
    public static string NormalizeQuery(string raw, bool rejectCjk, out bool hasAsciiLetter)
    {
        hasAsciiLetter = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string nfc = raw.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(nfc.Length);
        foreach (var ch in nfc)
        {
            if (IsNonLatinScript(ch))
            {
                if (rejectCjk)
                {
                    hasAsciiLetter = false;
                    return string.Empty;
                }

                continue;
            }

            if (TryMapRomanNumeral(ch, out var digitStr, out _))
            {
                sb.Append(digitStr);
                continue;
            }

            if (ch == '×')
            {
                sb.Append('x');
                hasAsciiLetter = true;
                continue;
            }

            char normalized = NormalizeFullwidthAscii(ch);
            if (char.IsAsciiLetter(normalized))
            {
                sb.Append(char.ToLowerInvariant(normalized));
                hasAsciiLetter = true;
                continue;
            }

            if (char.IsAsciiDigit(normalized))
            {
                sb.Append(normalized);
                continue;
            }

            if (IsUmlautU(normalized))
            {
                sb.Append('v');
                hasAsciiLetter = true;
                continue;
            }

            if (char.IsLetter(normalized))
            {
                string folded = FoldLatinDiacritics(normalized);
                foreach (var fc in folded)
                {
                    if (char.IsAsciiLetter(fc))
                    {
                        sb.Append(char.ToLowerInvariant(fc));
                        hasAsciiLetter = true;
                    }
                }
            }
        }

        return sb.ToString();
    }

    public static PinyinTokens Convert(string title, string? originalTitle = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return new PinyinTokens(
                string.Empty,
                string.Empty,
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>());
        }

        title = title.Normalize(NormalizationForm.FormC);
        var syllables = ExtractSyllables(title);
        var fullPinyin = ConcatSyllables(syllables, useAlt: false, replaceCjkVWithU: false);
        var initials = BuildInitials(syllables, useAlt: false);

        var altFull = new HashSet<string>(StringComparer.Ordinal);
        var altInit = new HashSet<string>(StringComparer.Ordinal);
        var origTokens = new HashSet<string>(StringComparer.Ordinal);

        // 1. Support 'u' as fallback for 'v' (ü) ONLY on CJK Pinyin syllables (never corrupts English words like EVA/OVA).
        if (HasCjkV(syllables))
        {
            var uFull = ConcatSyllables(syllables, useAlt: false, replaceCjkVWithU: true);
            if (!string.IsNullOrEmpty(uFull))
            {
                altFull.Add(uFull);
            }
        }

        // 2. Alternate pronunciations (e.g. 咖喱 ka li, 哪吒 na zha, 谁 shui) and Roman numeral forms (II/III/Ⅱ/Ⅲ).
        if (HasAltSyllables(syllables))
        {
            var af = ConcatSyllables(syllables, useAlt: true, replaceCjkVWithU: false);
            var ai = BuildInitials(syllables, useAlt: true);
            if (!string.IsNullOrEmpty(af))
            {
                altFull.Add(af);
            }

            if (HasCjkV(syllables))
            {
                var afu = ConcatSyllables(syllables, useAlt: true, replaceCjkVWithU: true);
                if (!string.IsNullOrEmpty(afu))
                {
                    altFull.Add(afu);
                }
            }

            if (!string.IsNullOrEmpty(ai))
            {
                altInit.Add(ai);
            }
        }

        // 3. Also index CJK-only syllables directly from already-extracted CJK syllables
        // (avoids re-running Pinyin conversion and prevents false cross-punctuation phrase merges).
        var cjkOnly = syllables.Where(s => s.IsCjk).ToList();
        if (cjkOnly.Count > 0 && cjkOnly.Count < syllables.Count)
        {
            var ci = BuildInitials(cjkOnly, useAlt: false);
            if (ci.Length >= 2)
            {
                altInit.Add(ci);
            }

            var cf = ConcatSyllables(cjkOnly, useAlt: false, replaceCjkVWithU: false);
            if (cf.Length >= 2)
            {
                altFull.Add(cf);
                if (HasCjkV(cjkOnly))
                {
                    altFull.Add(ConcatSyllables(cjkOnly, useAlt: false, replaceCjkVWithU: true));
                }
            }

            if (HasAltSyllables(cjkOnly))
            {
                var cai = BuildInitials(cjkOnly, useAlt: true);
                if (cai.Length >= 2)
                {
                    altInit.Add(cai);
                }

                var caf = ConcatSyllables(cjkOnly, useAlt: true, replaceCjkVWithU: false);
                if (caf.Length >= 2)
                {
                    altFull.Add(caf);
                    if (HasCjkV(cjkOnly))
                    {
                        altFull.Add(ConcatSyllables(cjkOnly, useAlt: true, replaceCjkVWithU: true));
                    }
                }
            }
        }

        // 3b. Index subtitle segment after true subtitle delimiters ('：', ':', '—', " - ")
        // so searches like "cjjc" ("警察故事3：超级警察") or "spr" ("终结者2：审判日") match as ExactAlt.
        var subtitle = ExtractSubtitleSegment(title);
        if (subtitle is not null)
        {
            var subSyl = ExtractSyllables(subtitle);
            if (subSyl.Count > 0)
            {
                var si = BuildInitials(subSyl, useAlt: false);
                if (si.Length >= 2)
                {
                    altInit.Add(si);
                }

                var sf = ConcatSyllables(subSyl, useAlt: false, replaceCjkVWithU: false);
                if (sf.Length >= 2)
                {
                    altFull.Add(sf);
                    if (HasCjkV(subSyl))
                    {
                        altFull.Add(ConcatSyllables(subSyl, useAlt: false, replaceCjkVWithU: true));
                    }
                }

                if (HasAltSyllables(subSyl))
                {
                    var sai = BuildInitials(subSyl, useAlt: true);
                    if (sai.Length >= 2)
                    {
                        altInit.Add(sai);
                    }

                    var saf = ConcatSyllables(subSyl, useAlt: true, replaceCjkVWithU: false);
                    if (saf.Length >= 2)
                    {
                        altFull.Add(saf);
                        if (HasCjkV(subSyl))
                        {
                            altFull.Add(ConcatSyllables(subSyl, useAlt: true, replaceCjkVWithU: true));
                        }
                    }
                }
            }
        }

        // 4. Index OriginalTitle in its own lower-priority bucket so English abbreviations never outrank Chinese Pinyin.
        if (!string.IsNullOrWhiteSpace(originalTitle))
        {
            string foldedOrig = FoldTextToAscii(originalTitle);
            var origWords = AlnumRegex().Matches(foldedOrig).Select(m => m.Value).ToList();
            if (origWords.Count > 0)
            {
                string compact = string.Concat(origWords);
                if (compact.Length >= 4 && HasAsciiLetter(compact))
                {
                    origTokens.Add(compact);
                }

                // Require >= 3 words so 2-letter English initials ("tm" for The Matrix, "tc" for The Croods) don't pollute Pinyin searches.
                if (origWords.Count >= 3)
                {
                    string origInit = string.Concat(origWords.Select(w => w[0]));
                    if (origInit.Length >= 3 && HasAsciiLetter(origInit))
                    {
                        origTokens.Add(origInit);
                    }
                }
            }
        }

        // 5. Specific widely-known title aliases.
        foreach (var (sub, aInit, aFull) in CommonAliases)
        {
            if (title.Contains(sub, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var a in aInit)
                {
                    altInit.Add(a);
                }

                foreach (var a in aFull)
                {
                    altFull.Add(a);
                }
            }
        }

        // Remove duplicates already covered by primary tokens.
        altFull.Remove(fullPinyin);
        altFull.Remove(initials);
        altInit.Remove(initials);
        altInit.Remove(fullPinyin);
        origTokens.Remove(fullPinyin);
        origTokens.Remove(initials);
        origTokens.ExceptWith(altFull);
        origTokens.ExceptWith(altInit);

        return new PinyinTokens(
            fullPinyin,
            initials,
            altFull.Count > 0 ? altFull.ToArray() : Array.Empty<string>(),
            altInit.Count > 0 ? altInit.ToArray() : Array.Empty<string>(),
            origTokens.Count > 0 ? origTokens.ToArray() : Array.Empty<string>());
    }

    private static bool HasCjkV(List<Syllable> syllables)
    {
        foreach (var s in syllables)
        {
            if (s.IsCjk && s.Text.Contains('v', StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAltSyllables(List<Syllable> syllables)
    {
        foreach (var s in syllables)
        {
            if (s.AltText is not null)
            {
                return true;
            }
        }

        return false;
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

    private static string ConcatSyllables(List<Syllable> syllables, bool useAlt, bool replaceCjkVWithU)
    {
        var sb = new StringBuilder(syllables.Count * 4);
        foreach (var s in syllables)
        {
            string tok = useAlt && s.AltText is not null ? s.AltText : s.Text;
            if (replaceCjkVWithU && s.IsCjk && tok.Contains('v', StringComparison.Ordinal))
            {
                sb.Append(tok.Replace('v', 'u'));
            }
            else
            {
                sb.Append(tok);
            }
        }

        return sb.ToString();
    }

    private static string BuildInitials(List<Syllable> syllables, bool useAlt)
    {
        var sb = new StringBuilder(syllables.Count);
        foreach (var s in syllables)
        {
            string tok = useAlt && s.AltText is not null ? s.AltText : s.Text;
            if (tok.Length == 0)
            {
                continue;
            }

            // Preserve multi-digit numbers (e.g. "97", "1983") and Roman numeral alts ("ii", "iii", "iv") in initials.
            if (char.IsAsciiDigit(tok[0]) || (useAlt && !s.IsCjk && s.AltText is not null))
            {
                sb.Append(tok);
            }
            else
            {
                sb.Append(tok[0]);
            }
        }

        return sb.ToString();
    }

    private static List<Syllable> ExtractSyllables(string text)
    {
        var result = new List<Syllable>();
        int i = 0;
        while (i < text.Length)
        {
            // 1. Check curated polyphone phrases first (ordered longest/most-specific first).
            bool matchedPhrase = false;
            foreach (var (phrase, primarySyl, altSyl) in PolyphonePhrases)
            {
                if (i + phrase.Length <= text.Length &&
                    text.AsSpan(i, phrase.Length).SequenceEqual(phrase.AsSpan()))
                {
                    var pParts = primarySyl.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var aParts = altSyl?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    for (int k = 0; k < pParts.Length; k++)
                    {
                        string? alt = aParts is not null && k < aParts.Length && aParts[k] != pParts[k]
                            ? aParts[k]
                            : null;
                        result.Add(new Syllable(pParts[k], IsCjk: true, alt));
                    }

                    i += phrase.Length;
                    matchedPhrase = true;
                    break;
                }
            }

            if (matchedPhrase)
            {
                continue;
            }

            char rawCh = text[i];

            // 2. Contiguous CJK run -> convert via ToolGood.Words.Pinyin (stopping before any polyphone phrase).
            if (IsCjk(rawCh))
            {
                int start = i;
                i++;
                while (i < text.Length && IsCjk(text[i]) && !StartsWithPolyphonePhrase(text, i))
                {
                    i++;
                }

                string run = text[start..i];
                string py = WordsHelper.GetPinyin(run, " ");
                foreach (var part in py.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    string clean = CleanAsciiPinyin(part);
                    if (clean.Length > 0)
                    {
                        result.Add(new Syllable(clean, IsCjk: true));
                    }
                }

                continue;
            }

            // 3. Multiplication sign '×' (e.g. "D×D", "狂赌之渊××") -> separate 'x' syllable.
            if (rawCh == '×')
            {
                result.Add(new Syllable("x", IsCjk: false));
                i++;
                continue;
            }

            // 4. Unicode Roman numerals (e.g. Ⅱ, Ⅲ, Ⅳ).
            if (TryMapRomanNumeral(rawCh, out var digitVal, out var romanVal))
            {
                result.Add(new Syllable(digitVal, IsCjk: false, romanVal));
                i++;
                continue;
            }

            // 5. Contiguous ASCII (including fullwidth ASCII & accented Latin letters) or digits.
            char normCh = NormalizeFullwidthAscii(rawCh);
            if (char.IsAsciiDigit(normCh))
            {
                var sb = new StringBuilder();
                while (i < text.Length)
                {
                    char c = NormalizeFullwidthAscii(text[i]);
                    if (!char.IsAsciiDigit(c))
                    {
                        break;
                    }

                    sb.Append(c);
                    i++;
                }

                result.Add(new Syllable(sb.ToString(), IsCjk: false));
                continue;
            }

            if (char.IsAsciiLetter(normCh) || (char.IsLetter(normCh) && !IsCjk(rawCh)))
            {
                var sb = new StringBuilder();
                while (i < text.Length && !IsCjk(text[i]) && text[i] != '×' && !TryMapRomanNumeral(text[i], out _, out _))
                {
                    char c = NormalizeFullwidthAscii(text[i]);
                    if (char.IsAsciiLetter(c))
                    {
                        sb.Append(char.ToLowerInvariant(c));
                        i++;
                    }
                    else if (IsUmlautU(c))
                    {
                        sb.Append('v');
                        i++;
                    }
                    else if (char.IsLetter(c))
                    {
                        string folded = FoldLatinDiacritics(c);
                        if (folded.Length == 0)
                        {
                            break;
                        }

                        sb.Append(folded);
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (sb.Length == 0)
                {
                    i++;
                    continue;
                }

                string token = sb.ToString();
                if (token == "ii")
                {
                    result.Add(new Syllable("2", IsCjk: false, "ii"));
                }
                else if (token == "iii")
                {
                    result.Add(new Syllable("3", IsCjk: false, "iii"));
                }
                else if (token == "iv")
                {
                    result.Add(new Syllable("4", IsCjk: false, "iv"));
                }
                else
                {
                    result.Add(new Syllable(token, IsCjk: false));
                }

                continue;
            }

            // 6. Skip punctuation / whitespace / other symbols.
            i++;
        }

        return result;
    }

    private static string? ExtractSubtitleSegment(string title)
    {
        int splitIdx = -1;
        int skipLen = 1;

        for (int i = 0; i < title.Length; i++)
        {
            char ch = title[i];
            if (ch is '：' or ':' or '—')
            {
                splitIdx = i;
                skipLen = 1;
                while (splitIdx + skipLen < title.Length && title[splitIdx + skipLen] == '—')
                {
                    skipLen++;
                }

                break;
            }

            if (ch == '-' && i > 0 && i + 1 < title.Length && title[i - 1] == ' ' && title[i + 1] == ' ')
            {
                splitIdx = i;
                skipLen = 1;
                break;
            }
        }

        if (splitIdx < 0 || splitIdx + skipLen >= title.Length)
        {
            return null;
        }

        string sub = title[(splitIdx + skipLen)..].Trim();
        int cjkCount = 0;
        foreach (var ch in sub)
        {
            if (IsCjk(ch))
            {
                cjkCount++;
            }
        }

        return cjkCount >= 2 ? sub : null;
    }

    private static bool StartsWithPolyphonePhrase(string text, int idx)
    {
        foreach (var (phrase, _, _) in PolyphonePhrases)
        {
            if (idx + phrase.Length <= text.Length &&
                text.AsSpan(idx, phrase.Length).SequenceEqual(phrase.AsSpan()))
            {
                return true;
            }
        }

        return false;
    }

    private static char NormalizeFullwidthAscii(char ch)
    {
        if (ch >= '\uFF01' && ch <= '\uFF5E')
        {
            return (char)(ch - 0xFEE0);
        }

        return ch;
    }

    private static bool IsUmlautU(char ch)
    {
        return ch is 'ü' or 'Ü' or 'ǖ' or 'Ǖ' or 'ǘ' or 'Ǘ' or 'ǚ' or 'Ǚ' or 'ǜ' or 'Ǜ';
    }

    private static bool TryMapRomanNumeral(char ch, out string digit, out string roman)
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

    private static string FoldLatinDiacritics(char ch)
    {
        string decomposed = ch.ToString().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsAsciiLetter(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    private static string FoldTextToAscii(string text)
    {
        text = text.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text)
        {
            if (raw == '×')
            {
                sb.Append('x');
                continue;
            }

            if (TryMapRomanNumeral(raw, out var digit, out _))
            {
                sb.Append(' ').Append(digit).Append(' ');
                continue;
            }

            char ch = NormalizeFullwidthAscii(raw);
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (IsUmlautU(ch))
            {
                sb.Append('u');
            }
            else if (char.IsLetter(ch) && !IsCjk(raw))
            {
                sb.Append(FoldLatinDiacritics(ch));
            }
            else
            {
                sb.Append(' ');
            }
        }

        return sb.ToString();
    }

    private static string CleanAsciiPinyin(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (IsUmlautU(ch))
            {
                sb.Append('v');
            }
        }

        return sb.ToString();
    }
}
