using EcordiaAssess.Core;
using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EcordiaAssess.Portal.Pages.Assessor;

public sealed class ProfileModel(AssessDb db, AssessorService assessors) : AssessorPage(db)
{
    public sealed class InputModel
    {
        public string DisplayName { get; set; } = "";
        public string? Headline { get; set; }
        public string? Bio { get; set; }
        public string? Phone { get; set; }
        public string? ContactEmail { get; set; }
        public string? Postcode { get; set; }
        public int? TravelMiles { get; set; }
        public bool Remote { get; set; }
        public bool InPerson { get; set; }
        public string? Hourly { get; set; }
        public string? PerAssessment { get; set; }
        public string? Mileage { get; set; }
        public string? TravelHour { get; set; }
        public string? Day { get; set; }
        public string? HalfDay { get; set; }
        public string? VatNumber { get; set; }
        public int? Capacity { get; set; }
        public string? Availability { get; set; }
    }

    [BindProperty] public InputModel Input { get; set; } = new();

    private static string? Pounds(int? p) => p is { } x ? (x / 100m).ToString("0.00") : null;

    public void OnGet()
    {
        var a = Assessor;
        Input = new InputModel
        {
            DisplayName = a.DisplayName, Headline = a.Headline, Bio = a.Bio, Phone = a.Phone, ContactEmail = a.ContactEmail, Postcode = a.Postcode,
            TravelMiles = a.TravelMiles, Remote = a.Remote, InPerson = a.InPerson, Hourly = Pounds(a.HourlyPence), PerAssessment = Pounds(a.PerAssessmentPence),
            Mileage = Pounds(a.MileagePence), TravelHour = Pounds(a.TravelHourPence), Day = Pounds(a.DayPence), HalfDay = Pounds(a.HalfDayPence),
            VatNumber = a.VatNumber, Capacity = a.Capacity, Availability = a.Availability,
        };
    }

    public Task<IActionResult> OnPostAsync(CancellationToken ct) => TryKeep(async () =>
    {
        int? P(string? s, string what) => string.IsNullOrWhiteSpace(s) ? null : Money.Parse(s) ?? throw ApiProblem.Invalid($"Enter the {what} in pounds, for example 35 or 35.50.");
        var i = Input;
        await assessors.UpdateProfileAsync(Assessor, new ProfileInput(i.DisplayName, i.Headline, i.Bio, i.Phone, i.ContactEmail, i.Postcode, i.TravelMiles, i.Remote, i.InPerson,
            P(i.Hourly, "hourly rate"), P(i.PerAssessment, "per-assessment rate"), P(i.Mileage, "mileage rate"), P(i.TravelHour, "travel time rate"),
            P(i.Day, "day rate"), P(i.HalfDay, "half-day rate"), i.VatNumber, i.Capacity, i.Availability), ct);
        return Done("Profile saved.", "/Assessor", "See your dashboard");
    }, () => Task.CompletedTask);

    public Task<IActionResult> OnPostPausedAsync(bool paused, CancellationToken ct) => Try(async () =>
    {
        await assessors.SetPausedAsync(Assessor, paused, ct);
        return Done(paused ? "You're hidden from search. Bookings you have carry on." : "You're shown in search again.");
    });
}
