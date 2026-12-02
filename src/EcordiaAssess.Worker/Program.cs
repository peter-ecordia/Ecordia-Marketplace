using EcordiaAssess.Data;

// The Ecordia Assess worker: runs the time-based jobs on a server (lapsing requests, approving charges when the review
// window closes, refunds, card hold renewals, webhooks, reminders). Each job takes a JobLock, so running two copies
// side by side during an update is safe. A development portal runs the same jobs itself (Jobs:Enabled).
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAssess(builder.Configuration, builder.Environment);
builder.Services.AddAssessJobs();

var host = builder.Build();
host.Run();
