namespace IFA.Application.Courses.Commands
{
    public class ShareCourseCommand
    {
        public Guid CourseId { get; set; }
        public Guid SharedByLearnerId { get; set; }
        public string? RecipientEmail { get; set; }
        public string? Message { get; set; }
        public DateTime? ExpiresAt { get; set; }
    }

    public class ShareCourseResult
    {
        public string? ShareUrl { get; set; }
        public string? ShareCode { get; set; }
        public bool EmailQueued { get; set; }
        public DateTime ExpiresAt { get; set; }
    }
}
