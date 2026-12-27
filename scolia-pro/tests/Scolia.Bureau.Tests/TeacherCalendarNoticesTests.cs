using Scolia.Bureau.Api;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class TeacherCalendarNoticesTests
{
    [Fact]
    public void Periods_are_not_submission_deadlines_and_closed_encoding_is_explicit()
    {
        var today = new DateOnly(2026, 12, 10);
        var course = new DeliberationCourseDto(Guid.NewGuid(), 1, "Cours", "S1", 100, null, 3, 1, 0, 0, false, false);
        var period = new TeacherCalendarPeriodDto("S1", "Semestre 1", today.AddDays(-10), today.AddDays(1));
        var notices = TeacherCalendarNotices.Build([new TeacherCourseDto(Guid.NewGuid(), "INF1", course, 45, [period])],
            new DeliberationSettingsDto(false, true, false, 60), today);
        Assert.Contains(notices, n => n.When == "Encodage fermé" && n.Text.Contains("2 cote(s)") && n.Text.Contains("Attendez"));
        Assert.Contains(notices, n => n.Text.Contains("pas une date de remise"));
    }

    [Fact]
    public void Submitted_locked_and_empty_sheets_have_no_false_reminder()
    {
        var today = new DateOnly(2026, 12, 10);
        var c = new DeliberationCourseDto(Guid.NewGuid(), 1, "Cours", "S1", 100, null, 3, 3, 0, 0, false, false, true);
        var notes = TeacherCalendarNotices.Build([new TeacherCourseDto(Guid.NewGuid(), "INF1", c),
            new TeacherCourseDto(Guid.NewGuid(), "INF2", c with { SubmittedS1 = false, LockedS1 = true }),
            new TeacherCourseDto(Guid.NewGuid(), "INF3", c with { SubmittedS1 = false, Students = 0 })],
            new DeliberationSettingsDto(true, true, false, 60), today);
        Assert.Empty(notes);
    }
}
