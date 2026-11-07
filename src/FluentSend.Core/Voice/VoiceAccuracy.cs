using System.Text;
using System.Text.RegularExpressions;

namespace FluentSend.Core.Voice;

public enum VoiceWordEditKind { Substitution, Deletion, Insertion }
public enum VoiceCriticalKind { Name, Number, Date, Uncertainty, Negation }

public sealed record VoiceWordEdit(VoiceWordEditKind Kind, string? ReferenceWord, string? TranscriptWord)
{
    public override string ToString() => nameof(VoiceWordEdit);
}

public sealed record VoiceCriticalTerm(VoiceCriticalKind Kind, string Text)
{
    public override string ToString() => nameof(VoiceCriticalTerm);
}

public sealed record VoiceCriticalTermCheck(
    VoiceCriticalKind Kind, string Text, int ReferenceOccurrences, int TranscriptOccurrences,
    int ChangedReferenceOccurrences, int ChangedTranscriptOccurrences)
{
    public override string ToString() => nameof(VoiceCriticalTermCheck);
}

public sealed record VoiceAccuracyResult(
    int ReferenceWordCount, int Substitutions, int Deletions, int Insertions,
    IReadOnlyList<VoiceWordEdit> Edits, IReadOnlyList<VoiceCriticalTermCheck> CriticalTerms)
{
    public double WordErrorRate => (Substitutions + Deletions + Insertions) / (double)ReferenceWordCount;
    public override string ToString() => nameof(VoiceAccuracyResult);
}

public static partial class VoiceAccuracy
{
    public const int MaxCharacters = 4_000;
    public const int MaxWords = 256;
    public const int MaxCriticalTerms = 32;

    // Keep signs, decimals, dates and percentages intact. Keep Unicode marks attached to their base word.
    [GeneratedRegex(@"[-+−]?\p{Nd}+(?:[.,:/-]\p{Nd}+)*[%٪]?(?![\p{L}\p{N}\p{M}])|[\p{L}\p{N}][\p{L}\p{N}\p{M}\u200C\u200D]*(?:['’][\p{L}\p{N}][\p{L}\p{N}\p{M}\u200C\u200D]*)*")]
    private static partial Regex WordPattern();

    public static VoiceAccuracyResult Compare(
        string reference, string transcript, IReadOnlyList<VoiceCriticalTerm>? criticalTerms = null)
    {
        var expected = ReadWords(reference, nameof(reference));
        var actual = ReadWords(transcript, nameof(transcript));
        if (expected.Length == 0)
            throw new ArgumentException("Enter the words actually spoken.", nameof(reference));

        if (criticalTerms?.Count > MaxCriticalTerms)
            throw new ArgumentException($"Enter at most {MaxCriticalTerms} critical phrases.", nameof(criticalTerms));

        var distances = new int[expected.Length + 1, actual.Length + 1];
        for (var i = 1; i <= expected.Length; i++)
            distances[i, 0] = i;
        for (var j = 1; j <= actual.Length; j++)
            distances[0, j] = j;
        for (var i = 1; i <= expected.Length; i++)
        {
            for (var j = 1; j <= actual.Length; j++)
            {
                var replacementCost = Equal(expected[i - 1], actual[j - 1]) ? 0 : 1;
                distances[i, j] = Math.Min(
                    distances[i - 1, j - 1] + replacementCost,
                    Math.Min(distances[i - 1, j], distances[i, j - 1]) + 1);
            }
        }

        var edits = new List<VoiceWordEdit>();
        var matchedActual = new int[expected.Length];
        var matchedExpected = new int[actual.Length];
        Array.Fill(matchedActual, -1);
        Array.Fill(matchedExpected, -1);
        int substitutions = 0, deletions = 0, insertions = 0;
        var referenceEnd = expected.Length;
        var transcriptEnd = actual.Length;
        while (referenceEnd > 0 || transcriptEnd > 0)
        {
            var distance = distances[referenceEnd, transcriptEnd];
            if (referenceEnd > 0 && transcriptEnd > 0)
            {
                var referenceIndex = referenceEnd - 1;
                var transcriptIndex = transcriptEnd - 1;
                if (Equal(expected[referenceIndex], actual[transcriptIndex]))
                {
                    matchedActual[referenceIndex] = transcriptIndex;
                    matchedExpected[transcriptIndex] = referenceIndex;
                    referenceEnd--;
                    transcriptEnd--;
                    continue;
                }

                // Prefer one substitution over splitting a tie into separate edits.
                if (distance == distances[referenceIndex, transcriptIndex] + 1)
                {
                    edits.Add(new(VoiceWordEditKind.Substitution, expected[--referenceEnd].Text, actual[--transcriptEnd].Text));
                    substitutions++;
                    continue;
                }
            }

            if (referenceEnd > 0 && distance == distances[referenceEnd - 1, transcriptEnd] + 1)
            {
                edits.Add(new(VoiceWordEditKind.Deletion, expected[--referenceEnd].Text, null));
                deletions++;
            }
            else
            {
                edits.Add(new(VoiceWordEditKind.Insertion, null, actual[--transcriptEnd].Text));
                insertions++;
            }
        }

        edits.Reverse();
        var checks = new List<VoiceCriticalTermCheck>();
        if (criticalTerms is not null)
        {
            foreach (var term in criticalTerms)
            {
                var phrase = ReadWords(term.Text, nameof(criticalTerms));
                if (phrase.Length == 0)
                    throw new ArgumentException("Enter words after each critical phrase label.", nameof(criticalTerms));

                var (referenceCount, changedReference) = CountOccurrences(phrase, expected, matchedActual);
                var (transcriptCount, changedTranscript) = CountOccurrences(phrase, actual, matchedExpected);
                checks.Add(new(term.Kind, term.Text, referenceCount, transcriptCount, changedReference, changedTranscript));
            }
        }

        return new(expected.Length, substitutions, deletions, insertions, edits.AsReadOnly(), checks.AsReadOnly());
    }

    private static (int Count, int Changed) CountOccurrences(Word[] phrase, Word[] words, int[] matches)
    {
        int count = 0, changed = 0;
        for (var start = 0; start <= words.Length - phrase.Length; start++)
        {
            var offset = 0;
            while (offset < phrase.Length && Equal(phrase[offset], words[start + offset]))
                offset++;
            if (offset != phrase.Length)
                continue;

            count++;
            var matchStart = matches[start];
            if (matchStart >= 0)
            {
                offset = 1;
                while (offset < phrase.Length && matches[start + offset] == matchStart + offset)
                    offset++;
                if (offset == phrase.Length)
                    continue;
            }

            changed++;
        }

        return (count, changed);
    }

    private static Word[] ReadWords(string text, string parameterName)
    {
        if (text.Length > MaxCharacters)
            throw new ArgumentException($"Use at most {MaxCharacters} characters per entry.", parameterName);

        var words = new List<Word>();
        foreach (Match match in WordPattern().Matches(text))
        {
            if (words.Count == MaxWords)
                throw new ArgumentException($"Use at most {MaxWords} words per entry.", parameterName);

            var word = match.Value;
            var comparison = word.Replace('’', '\'').Replace('−', '-').Normalize(NormalizationForm.FormC);
            words.Add(new(word, comparison));
        }

        return words.ToArray();
    }

    private static bool Equal(Word first, Word second) =>
        string.Equals(first.Comparison, second.Comparison, StringComparison.OrdinalIgnoreCase);

    private readonly record struct Word(string Text, string Comparison);
}
