using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;

namespace EcordiaAssess.Portal.Pages.Centre.Messages;

public sealed class CentreThreadModel(AssessDb db, MessagingService messaging) : ThreadPageBase(db, messaging);
