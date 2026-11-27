using System.Text.Json;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;

namespace IFA.Infrastructure.Services;

public static class StudioMaterials
{
    public static string UrlType(Uri uri) => SourceIngestionService.ExtractYouTubeId(uri) != null ? "Video" :
        Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
        {
            ".pdf" => "Pdf",
            ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" => "Image",
            ".mp4" or ".webm" or ".mov" => "Video",
            ".ppt" or ".pptx" => "Ppt",
            ".doc" or ".docx" => "Document",
            _ => "Website"
        };

    public static bool IsReferenceUrl(Uri uri) => UrlType(uri) switch
    {
        "Image" or "Ppt" or "Document" => true,
        "Video" => SourceIngestionService.ExtractYouTubeId(uri) == null,
        _ => false
    };

    internal sealed record ModulePlan(Guid ModuleId, Guid[] SourceIds, string[] Topics);
    internal sealed record AnalysisResult(Guid ProjectId, Guid CourseId, List<ModulePlan>? Modules);
    internal sealed record Source(AuthoringSource Authoring, ProjectSource Material);
    internal sealed record Outline(string Title, string Summary, int Hours, string[] Topics, List<Source> Sources);
    private sealed record Group(string ModuleKey, string Title, string[]? SourceUrls, Guid[]? AssetIds);
    private sealed record Constraints(Group[]? MaterialModules);
    private sealed record SourceMetadata(string? ModuleKey, string? ModuleTitle, string? Title);

    internal static List<Outline> BuildOutline(string constraintsJson, List<Source> sources, CourseBlueprintDocument? blueprint)
    {
        var planned = JsonSerializer.Deserialize<Constraints>(constraintsJson, JsonSerializerOptions.Web)?.MaterialModules ?? [];
        var metadata = sources.ToDictionary(source => source.Authoring.Id, source =>
            JsonSerializer.Deserialize<SourceMetadata>(source.Authoring.MetadataJson, JsonSerializerOptions.Web));
        // Older attached sources store the group on the source itself, not in the creation request.
        var groups = planned.ToList();
        foreach (var item in metadata.Values)
        {
            if (!string.IsNullOrWhiteSpace(item?.ModuleKey) && groups.All(group => group.ModuleKey != item.ModuleKey))
                groups.Add(new Group(item.ModuleKey, item.ModuleTitle ?? item.Title ?? item.ModuleKey, null, null));
        }

        var result = new List<Outline>();
        foreach (var group in groups)
        {
            var locators = (group.SourceUrls ?? []).Concat((group.AssetIds ?? []).Select(id => $"asset:{id}"));
            var members = locators.Join(sources, locator => locator, source => source.Authoring.Locator, (_, source) => source, StringComparer.Ordinal)
                .Concat(sources.Where(source => metadata[source.Authoring.Id]?.ModuleKey == group.ModuleKey)).Distinct().ToList();
            if (members.Count == 0) continue;
            var urls = members.Select(source => source.Material.Url).ToHashSet(StringComparer.Ordinal);
            var matched = blueprint?.Modules.FirstOrDefault(module => module.Sources.All(source => urls.Contains(source.Url)));
            var topics = blueprint?.Modules.SelectMany(module => module.Chapters)
                .Where(chapter => chapter.SourceUrls.All(urls.Contains)).Select(chapter => chapter.Title).Distinct().Take(8).ToArray() ?? [];
            result.Add(new(group.Title, matched?.Description ?? $"Study the materials selected for {group.Title}.", matched?.EstimatedHours ?? 1, topics, members));
        }
        if (groups.Count == 0 && blueprint != null)
        {
            foreach (var module in blueprint.Modules)
            {
                var urls = module.Sources.Select(source => source.Url).ToHashSet(StringComparer.Ordinal);
                result.Add(new(module.Title, module.Description, module.EstimatedHours, module.Chapters.Select(chapter => chapter.Title).ToArray(),
                    sources.Where(source => urls.Contains(source.Material.Url)).ToList()));
            }
        }
        var remaining = sources.Except(result.SelectMany(module => module.Sources)).ToList();
        if (remaining.Count != 0)
            result.Add(new(result.Count == 0 ? "Course materials" : "Additional materials", "Review the materials selected by your educator.", 1, [], remaining));
        return result;
    }

    internal static Lesson ResourceLesson(ProjectSource source, Guid moduleId, int number, DateTime now)
    {
        var url = source.Url;
        Uri? uri = null;
        if (url.StartsWith("/api/assets/", StringComparison.Ordinal))
        {
            if (!url.EndsWith("/download", StringComparison.Ordinal) || url.Length != "/api/assets//download".Length + 36
                || !Guid.TryParseExact(url.AsSpan("/api/assets/".Length, 36), "D", out _))
                throw new InvalidOperationException("The uploaded material link is invalid.");
        }
        else
        {
            uri = SourceIngestionService.ValidateSourceUri(url);
            url = uri.AbsoluteUri;
        }
        var target = url.Replace("(", "%28").Replace(")", "%29").Replace("<", "%3C").Replace(">", "%3E");
        var youtube = uri == null ? null : SourceIngestionService.ExtractYouTubeId(uri);
        return new Lesson
        {
            ModuleId = moduleId,
            LessonNumber = number,
            Title = source.Title[..Math.Min(200, source.Title.Length)],
            Summary = "Material selected by your educator.",
            ContentMarkdown = source.Type == "Image" ? $"![Course image]({target})\n\n[Open original image]({target})" : $"[Open original material]({target})",
            YouTubeVideoId = youtube,
            VideoUrl = source.Type == "Video" && youtube == null && url.Length <= 2000 ? url : null,
            ReadingTimeMinutes = 1,
            CreatedAt = now
        };
    }
}
