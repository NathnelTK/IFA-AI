using System.Data;
using System.Text.Json;
using IFA.Domain.Entities;
using IFA.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IFA.Infrastructure.Data;

internal static class WetforgeDemoSeeder
{
    private static readonly Guid WorkspaceId = new("8ccbcc5b-7bc9-4327-923c-6b6962ff0fd8");
    private static readonly Guid CourseId = new("36d4e171-a085-4607-9a3d-c07f41eeb06c");
    private const string Slug = "wetforge";
    private const string Name = "Wetforge";
    private const string CourseTitle = "Getting Started with Wetforge";

    public static async Task SeedAsync(ApplicationDbContext db, ILogger logger)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        // The workspace is the installation marker. Never repair an owner's edits, deletions or unpublish action.
        if (await db.EducatorWorkspaces.AnyAsync(workspace => workspace.Id == WorkspaceId)) return;
        if (await db.EducatorWorkspaces.AnyAsync(workspace => workspace.Slug == Slug)
            || await db.OrganizationSites.AnyAsync(site => site.Slug == Slug)
            || await db.PublicSlugAliases.AnyAsync(alias => alias.TargetType == "Organization" && alias.Slug == Slug)
            || await db.Courses.AnyAsync(course => course.Id == CourseId))
        {
            logger.LogWarning("Skipping the Wetforge demo: its slug or course identity is already in use. Existing data was not changed.");
            return;
        }

        var educator = await db.Learners.SingleAsync(account => account.Email == DemoAccounts.EducatorEmail);
        var now = DateTime.UtcNow;
        db.EducatorWorkspaces.Add(new EducatorWorkspace
        {
            Id = WorkspaceId, Name = Name, Slug = Slug, Type = EducatorWorkspaceType.Organization,
            Status = EducatorWorkspaceStatus.Verified, CreatedByAccountId = educator.Id, CreatedAt = now, UpdatedAt = now
        });
        var membership = new WorkspaceMembership
        {
            WorkspaceId = WorkspaceId, AccountId = educator.Id, Role = WorkspaceMembershipRole.Owner,
            State = WorkspaceMembershipState.Active, AcceptedAt = now
        };
        db.WorkspaceMemberships.Add(membership);
        educator.AuthorizationVersion++;
        db.WorkspaceInstructorProfiles.Add(new WorkspaceInstructorProfile
        {
            MembershipId = membership.Id, DisplayName = educator.Name, Title = "Workshop instructor",
            Bio = "Teaches course design by pairing each short demonstration with a task learners can check for themselves."
        });

        AddSite(db, educator.Name, now);
        var course = BuildCourse(educator.Id, now);
        db.Courses.Add(course);
        var project = new EducatorProject
        {
            WorkspaceId = WorkspaceId, EducatorLearnerId = educator.Id, CourseId = course.Id,
            Title = course.Title, Description = course.Description, Status = "Published"
        };
        db.EducatorProjects.Add(project);
        db.AuthoringProjects.Add(new AuthoringProject
        {
            Id = project.Id, LegacyEducatorProjectId = project.Id, WorkspaceId = WorkspaceId, CourseId = course.Id,
            CreatedByAccountId = educator.Id, Mode = AuthoringMode.Manual, State = AuthoringProjectState.PublishReady,
            Title = course.Title
        });
        db.LegacyProjectAliases.Add(new LegacyProjectAlias { LegacyProjectId = project.Id, AuthoringProjectId = project.Id });
        await db.SaveChangesAsync();

        // Site, drafts, immutable release, open cohort and publication event must either all exist or none exist.
        await new CourseReleaseService(db, TimeProvider.System).PublishInTransactionAsync(course.Id, educator.Id);
        await transaction.CommitAsync();
        logger.LogInformation("Seeded Wetforge at /org/wetforge and its beginner course at /courses/{CourseId}.", course.Id);
    }

    private static void AddSite(ApplicationDbContext db, string instructor, DateTime now)
    {
        var site = new OrganizationSite
        {
            WorkspaceId = WorkspaceId, Slug = Slug, Name = Name, IsPublished = true, PublishedAt = now,
            ThemeJson = """{"accent":"#175b54"}""",
            SeoJson = """{"description":"Learn your way around Wetforge: find a workshop, track your first lesson and build a useful course of your own."}"""
        };
        db.OrganizationSites.Add(site);
        var order = 0;
        void Page(OrganizationPageType type, string title, params object[] sections) => db.OrganizationSitePages.Add(new()
        {
            OrganizationSiteId = site.Id, PageType = type, Title = title, IsVisible = true, NavigationOrder = order++,
            SchemaJson = JsonSerializer.Serialize(new { sections })
        });
        static object Hero(string heading, string subheading) => new { type = "hero", heading, subheading };
        static object Text(string heading, string body) => new { type = "richText", heading, body };
        static object Courses(string heading) => new { type = "courseGrid", heading };

        Page(OrganizationPageType.Home, "Home",
            Hero("Welcome to Wetforge", "A practice school for your first day learning or teaching on Witforge."),
            Text("Start with one small task", "Open the beginner workshop below. By the end, you will have found a course, checked a saved lesson and planned a small workshop someone else can follow."),
            Courses("Your first workshop"));
        Page(OrganizationPageType.Courses, "Courses",
            Hero("The Wetforge course shelf", "New here? Start with Getting Started with Wetforge. It is free, self-paced and requires no uploads or special tools."),
            Courses("Open for enrollment"));
        Page(OrganizationPageType.About, "About",
            Hero("About Wetforge", "A place to practice the steps between finding a course and teaching one."),
            Text("How we teach", "Every workshop starts with a visible result. Instead of promising to understand progress, you mark a lesson complete, leave the page, and check that the result is still there. Instead of writing a whole course at once, you write a single instruction and test whether a newcomer can follow it."));
        Page(OrganizationPageType.Instructors, "Instructors",
            Hero("Meet your workshop instructor", "Learn the routine once, then reuse it with your own subject."),
            Text(instructor, "Your guide to Wetforge's first workshop uses a simple editorial test: could a new learner do the task, and could they tell if it worked? Look for a practice task and a way to check your work in each lesson."));
        Page(OrganizationPageType.Faq, "FAQ",
            Hero("Before you begin", "Answers to the questions that come up during a first visit."),
            new { type = "faq", items = new[]
            {
                new { question = "Do I need a teaching account?", answer = "No. Browse the site without signing in, then use a learner account to enroll and record progress. In the Studio workshop you can complete the design exercise on paper if you are not an educator." },
                new { question = "Does the workshop cost anything?", answer = "Getting Started with Wetforge uses free, open enrollment. You do not need a payment method, an AI subscription or an invitation." },
                new { question = "How do I return to my work?", answer = "Sign in with the same learner account and open the course from your learning library. Find the completed lesson in the curriculum; opening a page as a visitor or an educator preview does not record learner progress." }
            } });
    }

    private static Course BuildCourse(Guid educatorId, DateTime now)
    {
        var course = new Course
        {
            Id = CourseId, WorkspaceId = WorkspaceId, CreatorLearnerId = educatorId, CreatedByAccountId = educatorId,
            Title = CourseTitle, Slug = "getting-started-with-wetforge", ProviderName = Name,
            ShareCode = Guid.NewGuid().ToString("N").ToUpperInvariant(), Category = "Digital Skills", Level = "Beginner",
            Description = "Take your first Wetforge workshop from discovery to saved progress, then design a short workshop of your own.",
            Overview = "Follow a new learner from the public organization site into a course. Practice checking progress and feedback, then switch perspectives to turn a real task into a teachable lesson. Both learners and educators can complete every exercise.",
            TargetAudience = "First-time learners and educators", EstimatedDuration = "3 self-paced workshops",
            Prerequisites = "A learner account to save progress. Educator Studio is optional for the design exercises.",
            CompletionRule = "Complete the six lessons and score at least 75% on the final knowledge check.",
            PassingScorePercentage = 75, EnrollmentMode = "Open", Visibility = "Public",
            LearningObjectives = ["Find the right workshop and distinguish its public outline from enrollment.",
                "Verify saved lesson progress and use assessment feedback to plan a retry.",
                "Design a short lesson, preview it and check what a published release makes available."]
        };
        Module Module(string title, string summary)
        {
            var module = new Module
            {
                ModuleNumber = course.Modules.Count + 1, Title = title, Summary = summary,
                EstimatedHours = 1, GenerationStatus = ModuleGenerationStatus.Ready, GeneratedAt = now
            };
            course.Modules.Add(module);
            return module;
        }
        static void Lesson(Module module, string title, string summary, string markdown) => module.Lessons.Add(new Lesson
        {
            LessonNumber = module.Lessons.Count + 1, Title = title, Summary = summary,
            ContentMarkdown = markdown, ReadingTimeMinutes = 3
        });

        var discover = Module("Find your starting point", "Read a public course listing, decide if it fits and enter it as a learner.");
        Lesson(discover, "Read the course shelf", "Use the organization's navigation and the course outline before signing in.", """
            ## Walk the site as a visitor
            Wetforge is the school; Witforge is the platform that hosts it. In the school's navigation, About describes the teaching approach and Instructors tells you who wrote the workshop. Courses is the shelf of published offerings, not your personal record of enrollment.

            Open **Courses**, choose **Getting Started with Wetforge**, and read its objectives and curriculum. Compare the first module, about discovery, with the final one, about course design. If your aim is to teach a small skill, which module will help you write your own instructions?

            **Check your work:** Name the provider, the course and the module without treating them as the same thing: Wetforge offers Getting Started with Wetforge; the course contains a module called Design a first workshop.
            """);
        Lesson(discover, "Enroll without losing your place", "Distinguish a visitor, an enrolled learner and an educator preview.", """
            ## Turn a listing into a place to learn
            A public outline helps you decide; it does not create a learning record. On this course, check that enrollment is free and open. If prompted, sign in as a learner and return to the same course. Enroll once, then open the first lesson from the curriculum.

            An educator who owns the course sees its content in preview. That is useful for checking instructions, but preview deliberately does not record a student's work. To practice the learner flow, use a separate learner account rather than editing the course or buying anything.

            **Try it:** Leave the course and reopen it with the same learner account. You should be able to read the lesson without enrolling again. Seeing only the public outline is a reason to check the account and enrollment, not to create a second account.
            """);
        var study = Module("Make learning progress", "Practice one task, record completion and use feedback instead of guessing.");
        Lesson(study, "Check that a lesson is saved", "Run a before-and-after test of your learning record.", """
            ## Keep evidence, not just a progress bar
            Choose an unfinished lesson in the curriculum. Note its title and whether it already shows a completion mark. Read its task and write down a result: for example, "I can find the course from Wetforge's Courses page without using search."

            Once you have done the task, choose **Mark lesson complete**. Leave the lesson and return to it, or reload the course. Compare its completion mark with your note. Simply opening another lesson is navigation, not evidence of completion.

            **Check your work:** A saved completion survives returning to the same enrollment. If it does not, first check whether you are in educator preview or signed in as another person. Retrying the same saved action should not count as a second completed lesson.
            """);
        Lesson(study, "Use a knowledge check", "Review the lesson before retrying a missed question.", """
            ## Reason through a scenario
            Suppose Jo can read a public outline but cannot mark lessons complete. List two facts you would check before blaming a broken progress bar: which account is signed in, and whether that account actually joined the course. Enlarging the browser window or refreshing a public page changes neither fact.

            The final module contains a four-question knowledge check. Read every option, choose one per question, and submit once. A passing score here is 75%, or three correct answers out of four. Keep track of the score before using another attempt.

            **Try it:** If an answer surprised you, explain the difference between the action you chose and the action the learner needs. Find the matching lesson and revise that explanation before retrying; guessing consumes an attempt without finding the gap.
            """);
        var teach = Module("Design a first workshop", "Turn a real task into a small lesson and check it from the learner's perspective.");
        Lesson(teach, "Draft one observable task", "Use a result, an example and a check to design your first lesson.", """
            ## Make the outcome visible
            "Understand navigation" cannot be tested by watching a learner. Replace it with "From the Wetforge home page, open the beginner course and identify the first module." Now the starting point, action and result are all visible.

            On paper, or in a new private manual Studio draft you own, write one module and one lesson. Start the lesson with a task, give the shortest worked example that solves it, then give a different task to try. For example: demonstrate finding About, then ask the reader to find the instructor. Leave the shared example course unchanged.

            **Check your work:** Hand just your instructions to an imaginary first-time visitor. If the instructions start with "click there," replace "there" with the actual label. End with what the visitor will see if the task worked.
            """);
        Lesson(teach, "Preview, publish and share", "Separate a private editorial check from a public learner-facing release.", """
            ## Test both sides of the course
            Review the saved draft as an editor: does every module have a titled lesson with real instructions? Does the stated objective match the task? In a working Studio, preview your own draft. A preview is not a public release, and an editor link is not a link to share with students.

            Use this published course as your comparison. Visit the Wetforge Courses page in a signed-out browser. Open the course card and verify the title and outline without seeing editing controls. A learner signs in and enrolls to do the work; the educator can keep editing a draft without silently replacing the release a learner joined.

            **Finish the workshop:** Write a three-line handoff for a new learner: where to start, which course to choose, and how to verify one completed lesson. Then take the knowledge check below. No publishing permission is needed to complete this exercise.
            """);
        var quiz = new Quiz { Title = "Your first Wetforge workshop", Kind = QuizKind.Exam, OrderIndex = 1, PassingScorePercentage = 75 };
        void Question(string prompt, string[] options, int correct, string explanation) => quiz.Questions.Add(new()
        {
            Prompt = prompt, Options = [.. options], CorrectOptionIndex = correct, Explanation = explanation,
            TargetSkillName = "Using Wetforge", BloomTaxonomyLevel = "Apply"
        });
        Question("A visitor wants to see what Wetforge teaches without joining. Where should they start?",
            ["Studio settings", "The Courses page on the Wetforge site", "Someone else's learning library"], 1,
            "The public course shelf and outline are available before sign-in or enrollment.");
        Question("Which observation shows that a learner's lesson completion was saved?",
            ["The course has a public link", "The next lesson opens", "The same enrollment still marks that lesson complete after reloading"], 2,
            "An enduring completion mark belongs to the learner's enrollment, not to the browser page or visitor.");
        Question("Which outcome gives a newcomer the clearest way to test their work?",
            ["Open the course shelf and identify its first workshop", "Understand all courses", "Become familiar with the website"], 0,
            "Opening the shelf and identifying a workshop gives the learner an action and an observable result.");
        Question("A teacher wants to share a workshop with new students. Which link should they check while signed out?",
            ["The editor for a private draft", "The learner-facing course linked from the published site", "Their own progress page"], 1,
            "The public listing is a safe entry point; preview, editing and personal progress pages are not enrollment links.");
        teach.Quizzes.Add(quiz);
        return course;
    }
}
