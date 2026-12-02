using EcordiaAssess.Data;
using EcordiaAssess.Portal.Infrastructure;

namespace EcordiaAssess.Portal.Pages.Assessor.Messages;

public sealed class AssessorThreadModel(AssessDb db, MessagingService messaging) : ThreadPageBase(db, messaging);
