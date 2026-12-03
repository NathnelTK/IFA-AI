using System;
using System.Collections.Generic;
using System.Text.Json;

namespace IFA.Domain.Entities
{
    /// <summary>
    /// A duplicate-concept, contradiction, or off-topic finding between project
    /// sources, plus the educator's resolution.
    /// </summary>
    public class SourceConflict
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ProjectId { get; set; }
        /// <summary>Duplicate | Conflict | Unrelated</summary>
        public string Kind { get; set; } = "Duplicate";
        public string SourceIds { get; set; } = string.Empty;
        public string Explanation { get; set; } = string.Empty;
        /// <summary>JSON list of AI-proposed resolution options.</summary>
        public string? SuggestedResolutions { get; set; }
        /// <summary>Studio: Keep or Exclude. Older projects may also have Remove, Merge or ManualNote.</summary>
        public string? Resolution { get; set; }
        public string? ManualNote { get; set; }
        /// <summary>Null until the educator resolves it. Ai | User</summary>
        public string? ResolvedBy { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Guid[] ParticipatingSources() => SourceIds.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty).Distinct().ToArray();

        public List<string> Suggestions()
        {
            if (string.IsNullOrWhiteSpace(SuggestedResolutions)) return [];
            try { return JsonSerializer.Deserialize<List<string>>(SuggestedResolutions) ?? []; }
            catch (JsonException) { return []; }
        }

        // Navigation properties
        public EducatorProject? Project { get; set; }
    }
}
