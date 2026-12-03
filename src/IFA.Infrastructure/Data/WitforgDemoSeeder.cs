using System.Text.Json;
using IFA.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace IFA.Infrastructure.Data;

internal static class WitforgDemoSeeder
{
    private const string Name = "witforg";
    private const string CourseTitle = "Introduction to Witforge";
    private static readonly Guid WorkspaceId = new("5b787147-99da-4690-9cc6-6bc3c4fa381d");
    private static readonly Guid CourseId = new("e5cff8db-3d4c-44ab-8348-d109593f43a1");

    public static Task SeedAsync(ApplicationDbContext db, ILogger logger) =>
        OrganizationDemoSeeder.SeedAsync(db, logger, WorkspaceId, Name, Name, CourseId, AddSite, BuildCourse);

    private static void AddSite(ApplicationDbContext db, Learner educator, WorkspaceMembership membership, DateTime now)
    {
        var site = new OrganizationSite
        {
            WorkspaceId = WorkspaceId, Name = Name, Slug = Name, ThemeJson = """{"accent":"#365847"}""",
            SeoJson = """{"description":"Visit the witforg teaching studio and take a first course on Witforge."}""",
            IsPublished = true, PublishedAt = now
        };
        db.OrganizationSites.Add(site);
        var order = 0;
        void Page(OrganizationPageType type, string heading, string body, string? grid = null)
        {
            var sections = new List<object> { new { type = "hero", heading }, new { type = "richText", body } };
            if (grid != null) sections.Add(new { type = grid });
            db.OrganizationSitePages.Add(new OrganizationSitePage { OrganizationSiteId = site.Id, PageType = type,
                Title = type.ToString(), NavigationOrder = order++, SchemaJson = JsonSerializer.Serialize(new { sections }) });
        }
        Page(OrganizationPageType.Home, "Start here with witforg", "This is the front door to our small teaching studio. New to Witforge? Choose Introduction to Witforge to try the full journey from course discovery to your first saved lesson.", "courseGrid");
        Page(OrganizationPageType.About, "How witforg teaches", "We teach by asking learners to make a small, checkable change. Find a course, finish one task, leave, and come back to see what was saved. Our introductory workshop works without paid tools or teaching permissions.");
        Page(OrganizationPageType.Courses, "The witforg course catalog", "Introduction to Witforge is a free, self-paced orientation. Review the outline as a visitor, then sign in to enroll and keep your own record of progress.", "courseGrid");
        Page(OrganizationPageType.Instructors, "Meet your guides", "The teaching profiles below belong to active members of our studio. In the introductory course, your instructor walks you through the same discovery and enrollment steps that a new learner sees.", "instructorGrid");
        db.CourseInstructorAssignments.Add(new CourseInstructorAssignment { CourseId = CourseId, MembershipId = membership.Id,
            AssignedByAccountId = educator.Id, AssignedAt = now });
    }

    private static Course BuildCourse(Guid educatorId, DateTime now)
    {
        var course = new Course
        {
            Id = CourseId, WorkspaceId = WorkspaceId, Title = CourseTitle, Slug = "introduction-to-witforge", ProviderName = Name,
            CreatedByAccountId = educatorId, CreatorLearnerId = educatorId, ShareCode = Guid.NewGuid().ToString("N").ToUpperInvariant(),
            Description = "Find an organization and its instructors, join a published course, and confirm your first saved learning activity.",
            Overview = "A short orientation to learning on Witforge: follow a public course listing into your library, record a lesson, and explain how public releases differ from private drafts.",
            Category = "Digital Skills", Level = "Beginner", TargetAudience = "First-time Witforge learners and educators",
            EstimatedDuration = "20 minutes", Prerequisites = "A learner account to record progress. No educator access or payment required.",
            LearningObjectives = ["Find the organization that teaches a course.", "Enroll and verify that your lesson completion persists.", "Distinguish a learner-facing release from an educator's working draft."],
            CompletionRule = "Complete the three lessons and pass the orientation check."
        };
        void Lesson(string moduleTitle, string lessonTitle, string summary, string body)
        {
            var module = new Module { ModuleNumber = course.Modules.Count + 1, Title = moduleTitle, Summary = summary,
                GenerationStatus = ModuleGenerationStatus.Ready, GeneratedAt = now };
            module.Lessons.Add(new Lesson { LessonNumber = 1, Title = lessonTitle, Summary = summary, ContentMarkdown = body, ReadingTimeMinutes = 4 });
            course.Modules.Add(module);
        }
        Lesson("Discover a school", "Read a listing before you enroll", "Use the public site to decide if the workshop fits.", """
            ## Follow the learner's route
            Open the witforg home page. Choose **About** to see how the studio teaches, then **Instructors** to see the people behind it. These pages are public: visiting them creates no enrollment or progress record.

            From **Courses**, open **Introduction to Witforge**. Find the provider name, the learning objectives, and the first module. Write down one outcome you want to practice. If you can identify the course without a Studio or editor link, you have found the public entry point.
            """);
        Lesson("Build a learning record", "Check a saved lesson", "Separate a visitor's preview from your personal progress.", """
            ## Make one result persist
            Sign in with a learner account and enroll in the free course. The course outline tells you what is available; your enrollment tells Witforge whose work to save. Educators previewing their own course do not create a student's progress record.

            Open the first lesson, do its task, then mark it complete. Return to your library and reopen the course. Compare the completion marker to the one you saw before. If they differ, check the signed-in account and enrollment before repeating the task.
            """);
        Lesson("Understand publishing", "Choose a link to share", "Tell the difference between the editor and a published release.", """
            ## Share a starting point, not your editor
            An educator can revise a draft without silently changing the release a learner joined. A Studio editing URL is for the teaching team, not for students. Use the public catalog as a visitor to find the course's learner-facing link instead.

            Write two sentences for a classmate: where to find Introduction to Witforge, and how to check that their first lesson was saved. Compare the instructions with your own trip through the site. Take the orientation check to finish.
            """);
        var quiz = new Quiz { Title = "Orientation check", Kind = QuizKind.Exam, OrderIndex = 1, PassingScorePercentage = 70 };
        quiz.Questions.Add(new Question { Prompt = "Which observation confirms your lesson progress was saved?",
            Options = ["The public course lists its modules", "The same enrollment still marks the lesson complete after reopening", "The educator can preview the lesson"],
            CorrectOptionIndex = 1, Explanation = "Progress belongs to a learner's enrollment; a public listing or editor preview does not record it.", TargetSkillName = "Checking learner progress" });
        course.Modules.Last().Quizzes.Add(quiz);
        return course;
    }
}
