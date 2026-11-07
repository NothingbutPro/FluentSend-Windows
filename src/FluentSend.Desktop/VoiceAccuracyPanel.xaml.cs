using System.Text;
using System.Windows;
using System.Windows.Controls;
using FluentSend.Core.Voice;

namespace FluentSend.Desktop;

public partial class VoiceAccuracyPanel : UserControl
{
    private string? _rawTranscript;

    public VoiceAccuracyPanel()
    {
        InitializeComponent();
        ReferenceBox.MaxLength = VoiceAccuracy.MaxCharacters;
        CriticalTermsBox.MaxLength = VoiceAccuracy.MaxCharacters;
    }

    internal void Clear()
    {
        _rawTranscript = null;
        RawTranscriptBox.Clear();
        ReferenceBox.Clear();
        CriticalTermsBox.Clear();
        ResetResults();
    }

    internal void SetTranscript(string rawTranscript)
    {
        Clear();
        if (rawTranscript.Length > VoiceAccuracy.MaxCharacters)
        {
            StatusText.Text = $"This result exceeds the {VoiceAccuracy.MaxCharacters}-character comparison limit.";
            return;
        }

        _rawTranscript = rawTranscript;
        RawTranscriptBox.Text = rawTranscript;
    }

    private void Input_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized && _rawTranscript is not null)
            ResetResults();
    }

    private void ResetResults()
    {
        CompareButton.IsEnabled = _rawTranscript is not null && !string.IsNullOrWhiteSpace(ReferenceBox.Text);
        StatusText.Text = "";
        DetailsBox.Clear();
        DetailsBox.Visibility = Visibility.Collapsed;
    }

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_rawTranscript is null)
            return;

        ResetResults();
        try
        {
            var result = VoiceAccuracy.Compare(ReferenceBox.Text, _rawTranscript, ReadCriticalTerms(CriticalTermsBox.Text));
            ShowResult(result);
        }
        catch (ArgumentException ex)
        {
            StatusText.Text = ex.Message.Split(Environment.NewLine)[0];
        }
    }

    private static List<VoiceCriticalTerm> ReadCriticalTerms(string text)
    {
        var terms = new List<VoiceCriticalTerm>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=');
            if (separator < 0)
                throw new ArgumentException("Put an equals sign between each category and phrase.");

            var label = line[..separator].Trim();
            if (!Enum.TryParse<VoiceCriticalKind>(label, ignoreCase: true, out var kind) ||
                !string.Equals(label, kind.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use Name, Number, Date, Uncertainty, or Negation for each critical phrase.");

            terms.Add(new(kind, line[(separator + 1)..].Trim()));
        }

        return terms;
    }

    private void ShowResult(VoiceAccuracyResult result)
    {
        StatusText.Text =
            $"Word error rate {result.WordErrorRate:P1} across {result.ReferenceWordCount} reference words. " +
            $"Substitutions {result.Substitutions} · Deletions {result.Deletions} · Insertions {result.Insertions}. " +
            "Check names, numbers, dates, uncertainty, and negation in context before relying on the transcript.";

        var details = new StringBuilder();
        foreach (var check in result.CriticalTerms)
        {
            details.Append($"{check.Kind} «{check.Text}» — ");
            if (check.ReferenceOccurrences == 0 && check.TranscriptOccurrences == 0)
            {
                details.AppendLine("absent from both texts");
            }
            else if (check.ChangedReferenceOccurrences > 0 || check.ChangedTranscriptOccurrences > 0)
            {
                details.AppendLine($"review · reference {check.ReferenceOccurrences}, speech result {check.TranscriptOccurrences}");
            }
            else
            {
                details.AppendLine($"matched in {check.ReferenceOccurrences} place(s)");
            }
        }

        if (result.CriticalTerms.Count > 0 && result.Edits.Count > 0)
            details.AppendLine();

        foreach (var edit in result.Edits)
        {
            details.AppendLine(edit.Kind switch
            {
                VoiceWordEditKind.Substitution => $"Substituted «{edit.ReferenceWord}» with «{edit.TranscriptWord}»",
                VoiceWordEditKind.Deletion => $"Omitted «{edit.ReferenceWord}»",
                _ => $"Added «{edit.TranscriptWord}»"
            });
        }

        if (details.Length > 0)
        {
            DetailsBox.Text = details.ToString().TrimEnd();
            DetailsBox.Visibility = Visibility.Visible;
        }
    }
}
