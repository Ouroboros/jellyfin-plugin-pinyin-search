using System.Text;
using NMeCab.Specialized;

namespace Jellyfin.Plugin.PinyinSearch;

/// <summary>
/// Converts Japanese Kanji + Kana text into searchable Romaji tokens using pure-managed
/// LibNMeCab + IPAdic morphological analysis, supplemented by common anime/cinema ateji overrides,
/// and delegates phonetic Romaji rendering (Hepburn + Kunrei + long vowels + sokuon) to <see cref="KanaConverter"/>.
/// Gracefully falls back to Kana-only conversion if the IpaDic directory is unavailable.
/// </summary>
public static class JapaneseKanjiConverter
{
    private const int MaxTokensPerText = 64;

    private static readonly object TaggerLock = new();
    private static MeCabIpaDicTagger? _tagger;
    private static bool _initAttempted;

    // Curated ateji / non-standard proper-noun readings that IPAdic splits differently.
    // Longer / more specific phrases MUST appear before shorter substrings.
    // Use spaces between words so MeCab preserves exact word boundaries for each morpheme.
    private static readonly (string Surface, string Hiragana)[] AtejiOverrides =
    [
        ("鬼滅の刃", "きめつ の やいば"),
        ("鬼滅", "きめつ"),
        ("空の境界", "から の きょうかい"),
        ("聖闘士星矢", "せいんと せいや"),
        ("聖闘士", "せいんと"),
        ("星矢", "せいや"),
        ("呪術廻戦", "じゅじゅつ かいせん"),
        ("廻戦", "かいせん"),
        ("灼眼", "しゃくがん"),
        ("鋼殻", "こうかく"),
        ("銀魂", "ぎんたま"),
        ("涼宮", "すずみや"),
        ("蟲師", "むしし"),
        ("宮﨑駿", "みやざき はやお"),
        ("宮崎駿", "みやざき はやお"),
        ("宮﨑", "みやざき"),
        ("宮崎", "みやざき"),
        ("新海誠", "しんかい まこと"),
        ("東京喰種", "とうきょう ぐーる"),
        ("喰種", "ぐーる"),
        ("幽☆遊☆白書", "ゆうゆう はくしょ"),
        ("幽遊白書", "ゆうゆう はくしょ"),
        ("賭ケグルイ", "かけぐるい"),
        ("化物語", "ばけものがたり"),
        ("傷物語", "きずものがたり"),
        ("偽物語", "にせものがたり"),
        ("終物語", "おわりものがたり"),
        ("とある魔術の禁書目録", "とある まじゅつ の いんでっくす"),
        ("禁書目録", "いんでっくす"),
        ("とある科学の超電磁砲", "とある かがく の れーるがん"),
        ("超電磁砲", "れーるがん"),
        ("聲の形", "こえ の かたち"),
    ];

    // Subset of strictly Japanese Shinjitai / kokuji characters (neither Simplified nor Traditional Chinese)
    // used to identify pure-Kanji Japanese titles when no Kana is present.
    private static readonly HashSet<char> JapaneseSpecificKanji =
    [
        '闘', '戦', '剣', '殻', '亜', '黙', '廻', '錬', '﨑', '桜', '沢', '駅', '気', '絵',
        '転', '仏', '仮', '児', '図', '団', '圧', '壊', '売', '変', '実', '対', '専', '届',
        '帰', '庁', '廃', '弾', '径', '従', '徳', '応', '恋', '悩', '悪', '払', '抜', '拝',
        '拡', '拠', '挙', '挟', '捜', '揺', '摂', '撃', '斉', '斎', '暁', '栄', '検', '権',
        '歓', '歯', '歴', '残', '殺', '浅', '浜', '涙', '渋', '渓', '満', '潜', '滝', '焼',
        '犠', '独', '狭', '猟', '獣', '畳', '発', '県', '研', '祈', '祉', '稲', '穀', '穂',
        '穏', '窃', '竜', '競', '続', '総', '緑', '緒', '練', '縁', '縄', '縦', '繁', '繊',
        '缶', '署', '翻', '聴', '脳', '臓', '舗', '芸', '茎', '荘', '菓', '蔵', '薬', '虚',
        '虜', '蛍', '蛮', '衛', '装', '褒', '覚', '覧', '観', '触', '訳', '証', '読', '譲',
        '豊', '賛', '辞', '込', '逓', '逮', '週', '逸', '酔', '釈', '鉄', '鉱', '銭', '録',
        '鎮', '関', '陥', '険', '随', '隠', '雑', '難', '霊', '静', '響', '頼', '顔', '顕',
        '類', '駆', '騒', '験', '髄', '髪', '鶏', '麦', '麺', '黄', '黒', '齢', '喰', '冴',
    ];

    public static bool ContainsJapaneseSpecificKanji(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (JapaneseSpecificKanji.Contains(ch))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Releases the underlying memory-mapped MeCab dictionary tagger on plugin shutdown.
    /// Safe to call multiple times; subsequent calls to <see cref="ExtractTokens"/> will lazily reopen if needed.
    /// </summary>
    public static void Shutdown()
    {
        lock (TaggerLock)
        {
            try
            {
                _tagger?.Dispose();
            }
            catch
            {
                // Ignore disposal races on shutdown
            }

            _tagger = null;
            _initAttempted = false;
        }
    }

    public static IReadOnlyList<string> ExtractTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<string>();
        }

        var tokens = new HashSet<string>(StringComparer.Ordinal);

        // Always include direct Kana tokens (handles pure Kana, loanwords, and fallback when IpaDic is absent).
        if (KanaConverter.ContainsKana(text))
        {
            foreach (var kt in KanaConverter.ExtractTokens(text))
            {
                tokens.Add(kt);
            }
        }

        // If no CJK Kanji present, KanaConverter already did all the work.
        if (!PinyinConverter.ContainsCjk(text))
        {
            return tokens.Count == 0 ? Array.Empty<string>() : tokens.ToArray();
        }

        string normalized = text.Normalize(NormalizationForm.FormC);
        string prepared = ApplyAtejiOverrides(normalized, tokens);

        MeCabIpaDicNode[]? nodes = ParseSafe(prepared);
        if (nodes is null || nodes.Length == 0)
        {
            // Fallback: if ateji override turned the text into Kana even without MeCab, extract Kana tokens.
            if (KanaConverter.ContainsKana(prepared))
            {
                foreach (var kt in KanaConverter.ExtractTokens(prepared))
                {
                    tokens.Add(kt);
                }
            }

            return tokens.Count == 0 ? Array.Empty<string>() : tokens.ToArray();
        }

        var fullReadingSb = new StringBuilder(prepared.Length * 2);
        var fullPronSb = new StringBuilder(prepared.Length * 2);
        var nounCompoundReading = new StringBuilder();
        var nounCompoundPron = new StringBuilder();
        int nounCompoundCount = 0;

        void FlushNounCompound()
        {
            if (nounCompoundCount >= 2)
            {
                AddKanaToTokens(nounCompoundReading.ToString(), tokens);
                if (nounCompoundPron.Length > 0 && nounCompoundPron.ToString() != nounCompoundReading.ToString())
                {
                    AddKanaToTokens(nounCompoundPron.ToString(), tokens);
                }
            }

            nounCompoundReading.Clear();
            nounCompoundPron.Clear();
            nounCompoundCount = 0;
        }

        foreach (var node in nodes)
        {
            string surface = node.Surface ?? string.Empty;
            if (string.IsNullOrWhiteSpace(surface))
            {
                FlushNounCompound();
                continue;
            }

            string pos = node.PartsOfSpeech ?? string.Empty;
            if (pos == "記号")
            {
                FlushNounCompound();
                continue;
            }

            string reading = ResolveNodeKana(node.Reading, surface);
            string pron = ResolveNodeKana(node.Pronounciation, surface);
            if (string.IsNullOrEmpty(pron))
            {
                pron = reading;
            }

            if (!string.IsNullOrEmpty(reading))
            {
                fullReadingSb.Append(reading);
                fullPronSb.Append(pron);
            }
            else if (HasAsciiAlnum(surface))
            {
                fullReadingSb.Append(surface);
                fullPronSb.Append(surface);
                FlushNounCompound();
                continue;
            }
            else
            {
                FlushNounCompound();
                continue;
            }

            // Track consecutive noun/prefix compounds (e.g. 実力+者 -> jitsuryokusha, 亜+人 -> ajin, 魔法+科 -> mahouka)
            bool isNounLike = pos is "名詞" or "接頭詞";
            if (isNounLike)
            {
                nounCompoundReading.Append(reading);
                nounCompoundPron.Append(pron);
                nounCompoundCount++;
            }
            else
            {
                FlushNounCompound();
            }

            // Index individual content morphemes (skip particles/auxiliaries like の/は/を/た/ない)
            if (pos is "名詞" or "動詞" or "形容詞" or "副詞" or "連体詞")
            {
                AddKanaToTokens(reading, tokens);
                if (pron != reading)
                {
                    AddKanaToTokens(pron, tokens);
                }
            }
        }

        FlushNounCompound();

        // Full-title Romaji from both Reading (e.g. kiminonaha, mahoukakoukou) and Pronounciation (e.g. kiminonawa, mahokakoko)
        string fullReading = fullReadingSb.ToString();
        if (fullReading.Length > 0 && KanaConverter.ContainsKana(fullReading))
        {
            foreach (var t in KanaConverter.ExtractTokens(fullReading))
            {
                tokens.Add(t);
            }
        }

        string fullPron = fullPronSb.ToString();
        if (fullPron.Length > 0 && fullPron != fullReading && KanaConverter.ContainsKana(fullPron))
        {
            foreach (var t in KanaConverter.ExtractTokens(fullPron))
            {
                tokens.Add(t);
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

    private static void AddKanaToTokens(string kana, HashSet<string> tokens)
    {
        if (string.IsNullOrEmpty(kana) || !KanaConverter.ContainsKana(kana))
        {
            return;
        }

        // Require >= 2 Kana letters per standalone morpheme so 1-kana readings (e.g. 子=コ, 日=ヒ, 名=ナ)
        // don't pollute short searches while still appearing inside full-title & compound tokens.
        int kanaLetters = 0;
        foreach (var ch in kana)
        {
            if (KanaConverter.IsKanaLetter(ch))
            {
                kanaLetters++;
            }
        }

        if (kanaLetters < 2)
        {
            return;
        }

        foreach (var t in KanaConverter.ExtractTokens(kana))
        {
            if (t.Length >= 3)
            {
                tokens.Add(t);
            }
        }
    }

    private static string ResolveNodeKana(string? mecabField, string surface)
    {
        if (!string.IsNullOrEmpty(mecabField) && mecabField != "*" && KanaConverter.ContainsKana(mecabField))
        {
            return mecabField;
        }

        if (KanaConverter.ContainsKana(surface))
        {
            return surface;
        }

        return string.Empty;
    }

    private static bool HasAsciiAlnum(string s)
    {
        foreach (var ch in s)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static string ApplyAtejiOverrides(string text, HashSet<string> tokens)
    {
        string result = text;
        foreach (var (surface, hira) in AtejiOverrides)
        {
            if (result.Contains(surface, StringComparison.Ordinal))
            {
                result = result.Replace(surface, hira, StringComparison.Ordinal);
                foreach (var word in hira.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    AddKanaToTokens(word, tokens);
                }
            }
        }

        return result;
    }

    private static MeCabIpaDicNode[]? ParseSafe(string text)
    {
        lock (TaggerLock)
        {
            if (_tagger is null && !_initAttempted)
            {
                _initAttempted = true;
                _tagger = TryCreateTagger();
            }

            if (_tagger is null)
            {
                return null;
            }

            try
            {
                return _tagger.Parse(text);
            }
            catch
            {
                return null;
            }
        }
    }

    private static MeCabIpaDicTagger? TryCreateTagger()
    {
        string? asmDir = Path.GetDirectoryName(typeof(JapaneseKanjiConverter).Assembly.Location);
        string[] candidates =
        [
            asmDir is not null ? Path.Combine(asmDir, "IpaDic") : string.Empty,
            Path.Combine(AppContext.BaseDirectory, "IpaDic"),
        ];

        foreach (var dir in candidates)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            if (!File.Exists(Path.Combine(dir, "sys.dic")) || !File.Exists(Path.Combine(dir, "char.bin")))
            {
                continue;
            }

            try
            {
                return MeCabIpaDicTagger.Create(dir);
            }
            catch
            {
                // Try next candidate
            }
        }

        return null;
    }
}
