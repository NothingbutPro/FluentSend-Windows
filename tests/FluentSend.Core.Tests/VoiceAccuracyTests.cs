using FluentSend.Core.Voice;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class VoiceAccuracyTests
{
    [Fact]
    public void Compare_reports_substitutions_deletions_and_insertions_against_the_reference()
    {
        var result = VoiceAccuracy.Compare(
            "send Mira the draft on Friday please",
            "send Nina the draft on Friday now thanks please");

        Assert.Equal(7, result.ReferenceWordCount);
        Assert.Equal(1, result.Substitutions);
        Assert.Equal(0, result.Deletions);
        Assert.Equal(2, result.Insertions);
        Assert.Equal(3d / 7, result.WordErrorRate);
        Assert.Collection(
            result.Edits,
            edit => Assert.Equal(new VoiceWordEdit(VoiceWordEditKind.Substitution, "Mira", "Nina"), edit),
            edit => Assert.Equal(new VoiceWordEdit(VoiceWordEditKind.Insertion, null, "now"), edit),
            edit => Assert.Equal(new VoiceWordEdit(VoiceWordEditKind.Insertion, null, "thanks"), edit));
    }

    [Fact]
    public void Compare_reports_deleted_words_when_the_transcript_is_empty()
    {
        var result = VoiceAccuracy.Compare("कल नहीं", "");

        Assert.Equal(2, result.Deletions);
        Assert.Equal(1, result.WordErrorRate);
        Assert.Equal(new VoiceWordEdit(VoiceWordEditKind.Deletion, "नहीं", null), result.Edits[1]);
    }

    [Theory]
    [InlineData("CAFÉ, I'll call। कल मैं आऊँगा।", "Cafe\u0301 i’ll call कल मैं आऊँगा", 0)]
    [InlineData("में काम", "मे काम", 1)]
    [InlineData("amount -5 on 2026-11-07", "amount 5 on 2026-11-08", 2)]
    [InlineData("rate 3.5%", "rate 35", 1)]
    public void Compare_normalizes_case_and_word_punctuation_but_preserves_word_marks_and_numeric_forms(
        string reference, string transcript, int substitutions)
    {
        var result = VoiceAccuracy.Compare(reference, transcript);

        Assert.Equal(substitutions, result.Substitutions);
        Assert.Equal(0, result.Deletions);
        Assert.Equal(0, result.Insertions);
    }

    [Fact]
    public void Compare_flags_marked_phrases_when_their_occurrences_change()
    {
        var result = VoiceAccuracy.Compare(
            "Maybe Meera Rao will not send 25 on 11/07",
            "Meera Roy will send 50 on 11/08",
            [
                new(VoiceCriticalKind.Name, "Meera Rao"),
                new(VoiceCriticalKind.Number, "25"),
                new(VoiceCriticalKind.Date, "11/07"),
                new(VoiceCriticalKind.Uncertainty, "maybe"),
                new(VoiceCriticalKind.Negation, "not"),
                new(VoiceCriticalKind.Name, "Roy")
            ]);

        Assert.Equal(6, result.CriticalTerms.Count);
        Assert.Equal(
            new VoiceCriticalTermCheck(VoiceCriticalKind.Name, "Roy", 0, 1, 0, 1),
            result.CriticalTerms[5]);
        Assert.All(result.CriticalTerms.Take(5), check =>
        {
            Assert.Equal(1, check.ReferenceOccurrences);
            Assert.Equal(0, check.TranscriptOccurrences);
            Assert.Equal(1, check.ChangedReferenceOccurrences);
            Assert.Equal(0, check.ChangedTranscriptOccurrences);
        });
    }

    [Fact]
    public void Compare_flags_an_insertion_that_breaks_one_of_two_marked_phrase_occurrences()
    {
        var result = VoiceAccuracy.Compare(
            "ask Meera Rao and thank Meera Rao",
            "ask Meera Devi Rao and thank Meera Rao",
            [new(VoiceCriticalKind.Name, "Meera Rao"), new(VoiceCriticalKind.Name, "Anu")]);

        Assert.Equal(
            new VoiceCriticalTermCheck(VoiceCriticalKind.Name, "Meera Rao", 2, 1, 1, 0),
            result.CriticalTerms[0]);
        Assert.Equal(
            new VoiceCriticalTermCheck(VoiceCriticalKind.Name, "Anu", 0, 0, 0, 0),
            result.CriticalTerms[1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   । ...")]
    public void Compare_rejects_reference_without_words(string reference)
    {
        Assert.Throws<ArgumentException>("reference", () => VoiceAccuracy.Compare(reference, "extra words"));
    }

    [Fact]
    public void Compare_bounds_the_input_before_alignment()
    {
        var tooLong = new string('x', VoiceAccuracy.MaxCharacters + 1);
        var tooManyWords = string.Concat(Enumerable.Repeat("a ", VoiceAccuracy.MaxWords + 1));

        Assert.Throws<ArgumentException>("reference", () => VoiceAccuracy.Compare(tooLong, "a"));
        Assert.Throws<ArgumentException>("transcript", () => VoiceAccuracy.Compare("a", tooLong));
        Assert.Throws<ArgumentException>("reference", () => VoiceAccuracy.Compare(tooManyWords, "a"));
        Assert.Throws<ArgumentException>("transcript", () => VoiceAccuracy.Compare("a", tooManyWords));
    }

    [Fact]
    public void Compare_keeps_insertions_above_one_hundred_percent()
    {
        var result = VoiceAccuracy.Compare("yes", "oh yes right now");

        Assert.Equal(3, result.WordErrorRate);
    }
}
