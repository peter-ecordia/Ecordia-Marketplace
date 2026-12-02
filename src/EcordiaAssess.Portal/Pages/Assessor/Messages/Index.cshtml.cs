using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EcordiaAssess.Portal.Pages.Assessor.Messages;

/// <summary>The assessor's marketplace inbox, covering all centres (section 11.3).</summary>
public sealed class AssessorInboxModel(AssessDb db, MessagingService messaging, SettingsService settings) : InboxPageBase(db, messaging)
{
    public int ReplyMin { get; private set; } = 5;
    public int ReplyDays { get; private set; } = 90;

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        ReplyMin = await settings.IntAsync(MessagingService.ReplyMin, 5);
        ReplyDays = await settings.IntAsync(MessagingService.ReplyDays, 90);
        await base.OnPageHandlerExecutionAsync(context, next);
    }
}
