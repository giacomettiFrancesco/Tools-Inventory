using System.Globalization;
using System.Text;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Instruments;

/// <summary>What is searched of an instrument: the texts by which people know it.</summary>
/// <param name="Id">Identifier.</param>
/// <param name="Code">Code.</param>
/// <param name="Description">Description.</param>
/// <param name="Type">Name of its type.</param>
/// <param name="Others">Serial, manufacturer, model, range, department, location, responsible, borrower. Null when not there.</param>
public sealed record SearchedInstrument(int Id, string Code, string Description, string Type, IReadOnlyList<string?> Others);

/// <summary>What has been understood of a text, and what it finds. The other filters of a page are applied beside it.</summary>
public sealed record SearchReading
{
    /// <summary>How well each instrument fits. Null when no word is left to look for: every instrument is good.</summary>
    public IReadOnlyDictionary<int, int>? Scores { get; init; }

    /// <summary>Words such as "scaduti", read as what they mean.</summary>
    public IReadOnlyList<InstrumentStatus> Statuses { get; init; } = [];
    public IReadOnlyList<InstrumentCondition> Conditions { get; init; } = [];
    public bool LateLoans { get; init; }
    public bool WithoutResponsible { get; init; }

    /// <summary>Words that no instrument has, with the ones used in their place.</summary>
    public IReadOnlyList<(string Written, string Used)> Corrections { get; init; } = [];

    /// <summary>What to point out in the results, in the simplified form of <see cref="TextSearch.Simplify"/>.</summary>
    public IReadOnlyList<string> Marks { get; init; } = [];

    /// <summary>When nothing is found: a word without which something is, and the text that is left.</summary>
    public IReadOnlyList<(string Word, string Left)> WithoutOne { get; init; } = [];

    /// <summary>The only instrument whose code is the whole text, written in haste: "cal7" for CAL-007.</summary>
    public int? OnlyCode { get; init; }
}

/// <summary>
/// The free search of lists, schedule and exports (FR-001, DEC-148). Every word must be in one of the texts of the instrument, also only
/// in part, in any order. First what is written; then the same word in the singular or in the plural; if a word is nowhere, a code
/// written without its signs and zeros; if it is not that either, the words that look most like it, and the page says so.
/// </summary>
public static class TextSearch
{
    /// <summary>What comes after stays together, as one text: nothing is ignored, and the work stays of a reasonable size.</summary>
    private const int MaximumWords = 8;

    /// <summary>As much as an export accepts. The page allows less: longer texts only come from an address written by hand.</summary>
    private const int MaximumLength = 200;

    /// <summary>Shorter ones look like too many others.</summary>
    private const int ShortestToCorrect = 4;
    private const int MostCorrections = 3;

    /// <summary>Links between words: whoever writes "chiave per dadi" does not look for "per".</summary>
    private static readonly HashSet<string> Links = ["di", "da", "del", "dello", "della", "dei", "degli", "delle", "il", "lo", "la", "gli", "le", "un", "una", "per", "con", "in", "nel", "nella", "al", "alla", "dal", "sul"];

    /// <summary>The words of the pages, in the singular and in the plural. The longest first: "prestiti in ritardo" is not "prestiti".</summary>
    private static readonly (string[] Words, Action<Meaning> Read)[] Meanings =
    [
        .. All("prestito in ritardo|prestiti in ritardo|in ritardo", m => m.Late = true),
        .. All("senza responsabile", m => m.Nobody = true),
        .. All("non idoneo|non idonea|non idonei|non idonee", m => m.Statuses.Add(InstrumentStatus.NotSuitable)),
        .. All("non soggetto|non soggetta|non soggetti|non soggette", m => m.Statuses.Add(InstrumentStatus.NotSubject)),
        .. All("non rintracciabile|non rintracciabili", m => m.Conditions.Add(InstrumentCondition.Untraceable)),
        .. All("in scadenza", m => m.Statuses.Add(InstrumentStatus.DueSoon)),
        .. All("da tarare", m => m.Statuses.Add(InstrumentStatus.ToBeCalibrated)),
        .. All("fuori servizio", m => m.Conditions.Add(InstrumentCondition.OutOfService)),
        .. All("in taratura", m => m.Conditions.Add(InstrumentCondition.InCalibration)),
        .. All("in prestito|prestito|prestiti", m => m.Conditions.Add(InstrumentCondition.OnLoan)),
        .. All("in uso", m => m.Conditions.Add(InstrumentCondition.InUse)),
        .. All("scaduto|scaduta|scaduti|scadute", m => m.Statuses.Add(InstrumentStatus.Expired)),
        .. All("valido|valida|validi|valide", m => m.Statuses.Add(InstrumentStatus.Valid)),
        .. All("dismesso|dismessa|dismessi|dismesse", m => m.Conditions.Add(InstrumentCondition.Retired)),
    ];

    public static SearchReading Read(string text, IReadOnlyList<SearchedInstrument> instruments)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(instruments);
        var meaning = new Meaning();
        var words = Words(text[..Math.Min(text.Length, MaximumLength)], meaning);
        // Types, places, makers and people are the same few texts thousands of times: each one is prepared once.
        var known = new Dictionary<string, Prepared>(StringComparer.Ordinal);
        var searched = words.Count == 0 ? [] : instruments.Select(i => new Simplified(i, known)).ToList();
        var corrections = new List<(string, string)>();
        words.RemoveAll(word => IsNearlyMeaning(word, searched, meaning, corrections));
        var reading = new SearchReading
        {
            Statuses = [.. meaning.Statuses],
            Conditions = [.. meaning.Conditions],
            LateLoans = meaning.Late,
            WithoutResponsible = meaning.Nobody,
            Corrections = corrections,
        };
        if (words.Count == 0)
        {
            return reading;
        }

        var marks = new List<string>();
        var found = words.Select(word => Find(word, searched, corrections, marks)).ToList();
        var scores = Both(found);
        return reading with
        {
            Scores = scores,
            Marks = [.. marks.Where(m => m.Length > 1).Distinct().OrderByDescending(m => m.Length)],
            WithoutOne = scores.Count > 0 || words.Count == 1 ? []
                : [.. words.Select((word, index) => (word.Written, Others: Both([.. found.Where((_, other) => other != index)]), Index: index)).Where(w => w.Others.Count > 0)
                    .Select(w => (w.Written, string.Join(' ', words.Where((_, other) => other != w.Index).Select(o => o.IsLiteral ? $"\"{o.Written}\"" : o.Written).Concat(meaning.Written))))],
            OnlyCode = OnlyCode(text, searched),
        };
    }

    /// <summary>
    /// The same text without capitals and accents, one character for each: what is found here is at the same place there. The decimal
    /// comma becomes a point, and µ the "u" that people type.
    /// </summary>
    public static string Simplify(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Create(text.Length, text, static (simple, original) =>
        {
            for (var i = 0; i < original.Length; i++)
            {
                simple[i] = original[i] == ',' && i > 0 && i + 1 < original.Length && char.IsAsciiDigit(original[i - 1]) && char.IsAsciiDigit(original[i + 1]) ? '.' : Simplify(original[i]);
            }
        });
    }

    private static char Simplify(char c)
    {
        if (c < 128)
        {
            return char.ToLowerInvariant(c);
        }

        if (c is 'µ' or 'μ')
        {
            return 'u';
        }

        // Half of a character that needs two: alone it cannot be taken apart.
        return char.IsSurrogate(c) ? c : char.ToLowerInvariant(c.ToString().Normalize(NormalizationForm.FormD)[0]);
    }

    /// <summary>The text cut in words, without those that say something else: a status, a condition, a link between two others.</summary>
    private static List<Word> Words(string text, Meaning meaning)
    {
        // Between quotation marks, exactly that: "scaduto" is then only a word.
        var parts = text.Split('"');
        var words = new List<Word>();
        for (var i = 0; i < parts.Length; i++)
        {
            var isLiteral = i % 2 == 1 && i < parts.Length - 1;
            if (isLiteral)
            {
                if (!string.IsNullOrWhiteSpace(parts[i]))
                {
                    words.Add(new Word(parts[i].Trim(), IsLiteral: true));
                }

                continue;
            }

            var free = parts[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length > 1 ? w.TrimEnd(',', ';') : w).Where(w => w.Length > 0).ToList();
            words.AddRange(Understand(free, meaning).Select(w => new Word(w, IsLiteral: false)));
        }

        var kept = words.Where(w => w.IsLiteral || !Links.Contains(w.Simple)).ToList();
        words = kept.Count > 0 || meaning.Written.Count > 0 ? kept : words;
        return words.Count <= MaximumWords ? words
            : [.. words.Take(MaximumWords - 1), new Word(string.Join(' ', words.Skip(MaximumWords - 1).Select(w => w.Written)), IsLiteral: true)];
    }

    private static List<string> Understand(List<string> words, Meaning meaning)
    {
        var simple = words.Select(Simplify).ToList();
        var left = new List<string>();
        for (var i = 0; i < words.Count;)
        {
            var (known, read) = Meanings.FirstOrDefault(m => m.Words.Length <= words.Count - i && simple.Skip(i).Take(m.Words.Length).SequenceEqual(m.Words));
            if (known is null)
            {
                left.Add(words[i++]);
                continue;
            }

            read(meaning);
            meaning.Written.Add(string.Join(' ', words.Skip(i).Take(known.Length)));
            i += known.Length;
        }

        return left;
    }

    /// <summary>"scadti", or "scadu" of who is still typing, unless some instrument has just that word.</summary>
    private static bool IsNearlyMeaning(Word word, List<Simplified> searched, Meaning meaning, List<(string, string)> corrections)
    {
        if (word.IsLiteral || word.Simple.Length < 5 || !word.Simple.All(char.IsAsciiLetter))
        {
            return false;
        }

        var (known, read) = Meanings.Where(m => m.Words.Length == 1)
            .Select(m => (Meaning: m, Distance: Distance(word.Simple, m.Words[0], 1)))
            .Where(m => m.Distance == 0 || (m.Distance == 1 && word.Simple.Length >= m.Meaning.Words[0].Length - 1))
            .OrderBy(m => m.Distance).Select(m => m.Meaning).FirstOrDefault();
        if (known is null || searched.Exists(i => i.Score(word, Stem(word.Simple)) > 0))
        {
            return false;
        }

        read(meaning);
        meaning.Written.Add(known[0]);
        corrections.Add((word.Written, known[0]));
        return true;
    }

    /// <summary>The instruments that have a word, and how well.</summary>
    private static Dictionary<int, int> Find(Word word, List<Simplified> searched, List<(string, string)> corrections, List<string> marks)
    {
        var stem = word.IsLiteral || word.Fragments is not null ? null : Stem(word.Simple);
        var found = Where(searched, i => i.Score(word, stem));
        if (found.Count > 0)
        {
            marks.AddRange(word.Fragments ?? (stem is null ? [word.Simple] : [word.Simple, stem]));
            return found;
        }

        if (word.IsLiteral || word.Fragments is not null)
        {
            return found;
        }

        // CAL-007 written as "cal7". Only with letters and digits: a number alone would find too much.
        if (Key(word.Simple) is { Length: > 1 } key && key.Any(char.IsAsciiDigit) && key.Any(char.IsAsciiLetter))
        {
            found = Where(searched, i => i.CodeKey == key ? 90 : i.SerialKey == key ? 40 : 0);
            // The number may not be finished yet: "cal7" also begins CAL-070.
            found = found.Count > 0 ? found : Where(searched, i => i.CodeKey.StartsWith(key, StringComparison.Ordinal) ? 40 : 0);
            if (found.Count > 0)
            {
                return found;
            }
        }

        // Never a number: 150 and 160 are not a slip of the finger.
        if (word.Simple.Length < ShortestToCorrect || !word.Simple.All(char.IsAsciiLetter))
        {
            return found;
        }

        var similar = Similar(word.Simple, searched);
        if (similar.Count == 0)
        {
            return found;
        }

        corrections.Add((word.Written, string.Join(", ", similar)));
        marks.AddRange(similar);
        return Where(searched, i => similar.Max(s => i.Score(new Word(s, IsLiteral: false), Stem(s))) is > 0 and var score ? Math.Max(1, score / 2) : 0);
    }

    private static Dictionary<int, int> Where(List<Simplified> searched, Func<Simplified, int> score) =>
        searched.Select(i => (i.Id, Score: score(i))).Where(i => i.Score > 0).ToDictionary(i => i.Id, i => i.Score);

    /// <summary>Every word must be there.</summary>
    private static Dictionary<int, int> Both(List<Dictionary<int, int>> found)
    {
        if (found.Count == 0)
        {
            return [];
        }

        var fewest = found.MinBy(f => f.Count)!;
        return fewest.Keys.Where(id => found.All(f => f.ContainsKey(id))).ToDictionary(id => id, id => found.Sum(f => f[id]));
    }

    /// <summary>The words most like this one among those of the instruments, the most used first.</summary>
    private static List<string> Similar(string word, List<Simplified> searched)
    {
        var allowed = word.Length < 8 ? 1 : 2;
        var best = allowed;
        var stem = Stem(word);
        var found = new List<(string Word, int Distance, int Uses)>();
        foreach (var group in searched.SelectMany(i => i.Words).Where(w => w.Length >= 3 && w.Length >= word.Length - allowed).CountBy(w => w).Where(w => w.Key.All(char.IsAsciiLetter)))
        {
            // Also only the beginning of a longer word: whoever is still typing has not finished it.
            var distance = Distance(word, group.Key, best);
            if (distance > best && stem is { Length: >= ShortestToCorrect } && Stem(group.Key) is { } other && other.Length <= stem.Length + allowed)
            {
                // The plural is not a second mistake: "calbri" is "calibro".
                distance = Distance(stem, other, best);
            }

            if (distance <= best)
            {
                best = distance;
                found.Add((group.Key, distance, group.Value));
            }
        }

        return [.. found.Where(f => f.Distance == best).OrderByDescending(f => f.Uses).ThenBy(f => f.Word, StringComparer.Ordinal).Take(MostCorrections).Select(f => f.Word)];
    }

    /// <summary>
    /// Letters to add, take away, change or exchange with the next one to go from the first to the second, or to a beginning of the second.
    /// More than the maximum when it is not worth going on.
    /// </summary>
    internal static int Distance(string from, string to, int maximum)
    {
        to = to[..Math.Min(to.Length, from.Length + maximum)];
        var (before, previous, current) = (new int[to.Length + 1], new int[to.Length + 1], new int[to.Length + 1]);
        for (var j = 0; j <= to.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= from.Length; i++)
        {
            current[0] = i;
            var smallest = i;
            for (var j = 1; j <= to.Length; j++)
            {
                var change = from[i - 1] == to[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + change);
                if (i > 1 && j > 1 && from[i - 1] == to[j - 2] && from[i - 2] == to[j - 1])
                {
                    current[j] = Math.Min(current[j], before[j - 2] + 1);
                }

                smallest = Math.Min(smallest, current[j]);
            }

            if (smallest > maximum)
            {
                return maximum + 1;
            }

            (before, previous, current) = (previous, current, before);
        }

        return previous.Min();
    }

    /// <summary>
    /// What singular and plural have in common: "calibro" and "calibri", "dinamometrica" and "dinamometriche". Null for what is too short,
    /// or has digits.
    /// </summary>
    internal static string? Stem(string word)
    {
        if (word.Length < 4 || !word.All(char.IsAsciiLetter))
        {
            return null;
        }

        var stem = word.TrimEnd('a', 'e', 'i', 'o', 'u');
        stem = stem.EndsWith('h') ? stem[..^1] : stem;
        return stem.Length >= 3 && stem.Length < word.Length ? stem : null;
    }

    /// <summary>A code as it is said: without signs, and without the zeros before a number.</summary>
    internal static string Key(string simple)
    {
        var key = new StringBuilder(simple.Length);
        for (var i = 0; i < simple.Length; i++)
        {
            var c = simple[i];
            var isZeroBefore = c == '0' && (i == 0 || !char.IsAsciiDigit(simple[i - 1]) || (key.Length > 0 && !char.IsAsciiDigit(key[^1]))) && i + 1 < simple.Length && char.IsAsciiDigit(simple[i + 1]);
            if (c is not ('-' or '_' or '.' or '/' or ' ') && !isZeroBefore)
            {
                key.Append(c);
            }
        }

        return key.ToString();
    }

    private static int? OnlyCode(string text, List<Simplified> searched)
    {
        var key = Key(Simplify(text.Trim()));
        return text.Length > Instrument.CodeMaximumLength || !key.Any(char.IsAsciiDigit) || !key.Any(char.IsAsciiLetter) ? null
            : searched.Where(i => i.CodeKey == key).Take(2).ToList() is [var only] ? only.Id : null;
    }

    private static IEnumerable<(string[], Action<Meaning>)> All(string phrases, Action<Meaning> read) => phrases.Split('|').Select(p => (p.Split(' '), read));

    private sealed class Meaning
    {
        public HashSet<InstrumentStatus> Statuses { get; } = [];
        public HashSet<InstrumentCondition> Conditions { get; } = [];
        public bool Late { get; set; }
        public bool Nobody { get; set; }

        /// <summary>As they were written.</summary>
        public List<string> Written { get; } = [];
    }

    private sealed record Word(string Written, bool IsLiteral)
    {
        public string Simple { get; } = Simplify(Written);

        /// <summary>The two signs that people use for "anything" cut the word in pieces, that must be there in this order. Null without them.</summary>
        public string[]? Fragments { get; } = !IsLiteral && Written.AsSpan().ContainsAny('*', '%') ? Simplify(Written).Split('*', '%').Where(f => f.Length > 0).ToArray() : null;
    }

    /// <summary>A text and, only if somebody asks for them, its words.</summary>
    private sealed class Prepared(string text)
    {
        private string[]? _words;

        public string Simple { get; } = Simplify(text);

        public string[] Words => _words ??= Cut(Simple);

        /// <summary>At every sign, whichever it is, but not at the point of "0.01".</summary>
        private static string[] Cut(string simple)
        {
            var words = new List<string>();
            var start = 0;
            for (var i = 0; i <= simple.Length; i++)
            {
                if (i < simple.Length && (char.IsLetterOrDigit(simple[i])
                    || (simple[i] == '.' && i > start && i + 1 < simple.Length && char.IsAsciiDigit(simple[i - 1]) && char.IsAsciiDigit(simple[i + 1]))))
                {
                    continue;
                }

                if (i > start)
                {
                    words.Add(simple[start..i]);
                }

                start = i + 1;
            }

            return [.. words];
        }
    }

    private sealed class Simplified
    {
        private readonly string _code;
        private readonly Prepared _description;
        private readonly Prepared _type;
        private readonly List<Prepared> _others;
        private readonly string? _serial;

        public Simplified(SearchedInstrument instrument, Dictionary<string, Prepared> known)
        {
            (Id, _code, _description, _type) = (instrument.Id, Simplify(instrument.Code), Prepare(instrument.Description), Prepare(instrument.Type));
            _others = new List<Prepared>(instrument.Others.Count);
            foreach (var other in instrument.Others)
            {
                if (!string.IsNullOrEmpty(other))
                {
                    _others.Add(Prepare(other));
                }
            }

            _serial = instrument.Others.Count > 0 ? instrument.Others[0] : null;

            Prepared Prepare(string text) => known.TryGetValue(text, out var prepared) ? prepared : known[text] = new Prepared(text);
        }

        public int Id { get; }

        public IEnumerable<string> Words => _description.Words.Concat(_type.Words).Concat(_others.SelectMany(o => o.Words));

        public string CodeKey => field ??= Key(_code);

        public string SerialKey => field ??= Key(Simplify(_serial ?? ""));

        /// <summary>The best place in which the word is. Zero: nowhere.</summary>
        public int Score(Word word, string? stem)
        {
            if (word.Fragments is { } fragments)
            {
                return Has(_code, fragments) || Has(_description.Simple, fragments) || Has(_type.Simple, fragments) || _others.Exists(o => Has(o.Simple, fragments)) ? 10 : 0;
            }

            var text = word.Simple;
            var isNumber = text.All(char.IsAsciiDigit);
            if (_code == text)
            {
                return 100;
            }

            // "12" is the number of STR-00012 before being a piece of STR-00120.
            if (isNumber && Numbers(_code).Any(n => n.TrimStart('0') == text.TrimStart('0')))
            {
                return 55;
            }

            if (_code.StartsWith(text, StringComparison.Ordinal))
            {
                return 50;
            }

            // Where the text is nowhere, not even in part, neither are its words: only then it is worth cutting them.
            var isDescribed = _description.Simple.Contains(text, StringComparison.Ordinal) || _type.Simple.Contains(text, StringComparison.Ordinal);
            if (isDescribed && Describes(w => w == text))
            {
                return 45;
            }

            if (stem is not null && (_description.Simple.Contains(stem, StringComparison.Ordinal) || _type.Simple.Contains(stem, StringComparison.Ordinal)) && Describes(w => IsForm(w, stem)))
            {
                return 40;
            }

            if (isDescribed && Describes(w => w.StartsWith(text, StringComparison.Ordinal)))
            {
                return 35;
            }

            if (_code.Contains(text, StringComparison.Ordinal))
            {
                return isNumber ? 15 : 30;
            }

            var best = isDescribed ? 12 : 0;
            foreach (var other in _others)
            {
                var at = other.Simple.IndexOf(text, StringComparison.Ordinal);
                best = Math.Max(best, at == 0 ? other.Simple.Length == text.Length ? 32 : 25 : at > 0 ? 12
                    : stem is not null && other.Simple.Contains(stem, StringComparison.Ordinal) && Array.Exists(other.Words, w => IsForm(w, stem)) ? 10 : 0);
            }

            return best;

            bool Describes(Predicate<string> check) => Array.Exists(_description.Words, check) || Array.Exists(_type.Words, check);
        }
        private static bool IsForm(string word, string stem) => word.StartsWith(stem, StringComparison.Ordinal) && Stem(word) == stem;

        private static bool Has(string text, string[] fragments)
        {
            var from = 0;
            foreach (var fragment in fragments)
            {
                var at = text.IndexOf(fragment, from, StringComparison.Ordinal);
                if (at < 0)
                {
                    return false;
                }

                from = at + fragment.Length;
            }

            return true;
        }

        private static IEnumerable<string> Numbers(string code)
        {
            for (var i = 0; i < code.Length;)
            {
                var start = i;
                while (i < code.Length && char.IsAsciiDigit(code[i]))
                {
                    i++;
                }

                if (i > start)
                {
                    yield return code[start..i];
                }
                else
                {
                    i++;
                }
            }
        }
    }
}
