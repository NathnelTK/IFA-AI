namespace IFA.API.Authentication;

// Opt out of the application-wide pending-educator redirect, not endpoint authorization.
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowPendingEducatorAttribute : Attribute { }
