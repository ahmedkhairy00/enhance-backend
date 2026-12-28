using Xunit;

// The platform summary is a global counter, and two collections running at once move it under the test that measures it:
// a workspace created by another class adds a user, a property, a project, a lead and its seeded media while
// PlatformConsoleTests is holding its "before" reading. One collection at a time keeps that measurement honest - nothing
// the test asserts changes, and no test is exempted or retried.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
