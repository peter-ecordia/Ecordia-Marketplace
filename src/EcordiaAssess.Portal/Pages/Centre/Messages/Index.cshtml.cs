using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;

namespace EcordiaAssess.Portal.Pages.Centre.Messages;

/// <summary>The centre's shared inbox (section 11.3).</summary>
public sealed class CentreInboxModel(AssessDb db, MessagingService messaging) : InboxPageBase(db, messaging);
