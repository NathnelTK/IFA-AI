using System.Text.RegularExpressions;

namespace IFA.Infrastructure.Services;

public static partial class LessonAssetLinks
{
    // Recognize the flat Markdown link/image syntax written by StudioMaterials and the lesson editor.
    // A bare ID, HTML attribute, external URL, query string or code sample is not a resource grant.
    [GeneratedRegex(@"!?\[(?:[^\[\]\\<>`]|\\[\[\]\\])*\]\(([^)\r\n]*)\)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ResourceBlock();

    public static HashSet<Guid> Downloads(string? video, string? captions, string markdown)
    {
        var ids = new HashSet<Guid>();
        void Add(string? url)
        {
            if (LocalVideoTranscriber.TryMediaUrl(url, out var id, out var derivative) && derivative == null) ids.Add(id);
        }
        Add(video); Add(captions);
        if (!markdown.Contains("/api/assets/", StringComparison.Ordinal)) return ids;
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        string? fence = null, htmlEnd = null;
        var paragraphEnd = -1;
        var plain = true;
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > paragraphEnd)
            {
                plain = true;
                for (paragraphEnd = i; paragraphEnd < lines.Length && !string.IsNullOrWhiteSpace(lines[paragraphEnd]); paragraphEnd++)
                    if (lines[paragraphEnd].IndexOfAny(['<', '>', '`']) >= 0) plain = false;
            }
            var line = lines[i].TrimEnd();
            var trimmed = line.TrimStart(' ');
            if (htmlEnd != null)
            {
                if (line.Contains(htmlEnd, StringComparison.OrdinalIgnoreCase)) htmlEnd = null;
                continue;
            }
            if (fence != null)
            {
                if (line.Length - trimmed.Length <= 3 && trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.Trim(fence[0]).Length == 0) fence = null;
                continue;
            }
            if (line.Length - trimmed.Length > 3 || trimmed.StartsWith('\t')) continue;
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            { fence = trimmed[..(trimmed.Length - trimmed.TrimStart(trimmed[0]).Length)]; continue; }
            if (line.Contains("<!--", StringComparison.Ordinal) && !line.Contains("-->", StringComparison.Ordinal)) { htmlEnd = "-->"; continue; }
            if (trimmed.StartsWith('<'))
            {
                var tag = new string(trimmed.Skip(1).TakeWhile(char.IsAsciiLetterOrDigit).ToArray());
                if (tag.Length > 0 && trimmed.Length > tag.Length + 1 && (char.IsWhiteSpace(trimmed[tag.Length + 1]) || trimmed[tag.Length + 1] == '>') && !trimmed.EndsWith("/>", StringComparison.Ordinal)
                    && tag.ToLowerInvariant() is not ("br" or "hr" or "img" or "input" or "source" or "track" or "meta" or "link")
                    && !trimmed.Contains($"</{tag}>", StringComparison.OrdinalIgnoreCase)) htmlEnd = $"</{tag}>";
                continue;
            }
            if (!plain) continue;
            foreach (Match link in ResourceBlock().Matches(trimmed))
                if (link.Index == 0 || char.IsWhiteSpace(trimmed[link.Index - 1])) Add(link.Groups[1].Value);
        }
        return ids;
    }
}
