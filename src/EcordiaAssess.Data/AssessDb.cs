using System.Data.Common;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EcordiaAssess.Data;

/// <summary>
/// Who the current database work is for. The interceptor stamps every SQL connection with it (SESSION_CONTEXT,
/// read-only) and the sec.BookingIsolation policy (database/001) filters every booking table against it.
/// </summary>
public sealed record DbScope(Guid? CentreId, Guid? AssessorId, bool Platform)
{
    private static readonly AsyncLocal<DbScope?> CurrentScope = new();

    public static DbScope? Current => CurrentScope.Value;

    public static DbScope ForCentre(Guid centreId) => new(centreId, null, false);
    public static DbScope ForAssessor(Guid assessorId) => new(null, assessorId, false);
    public static DbScope ForPlatform() => new(null, null, true);

    public static IDisposable Use(DbScope scope)
    {
        var before = CurrentScope.Value;
        CurrentScope.Value = scope;
        return new Restore(before);
    }

    private sealed class Restore(DbScope? before) : IDisposable
    {
        public void Dispose() => CurrentScope.Value = before;
    }
}

public sealed class ScopeInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var cmd = Build(connection);
        cmd?.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var cmd = Build(connection);
        if (cmd is not null) await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DbCommand? Build(DbConnection connection)
    {
        var scope = DbScope.Current;
        if (scope is null) return null;
        var cmd = connection.CreateCommand();
        if (scope.Platform)
            cmd.CommandText = "EXEC sys.sp_set_session_context @key = N'Platform', @value = 1, @read_only = 1;";
        else if (scope.CentreId is { } c)
        {
            cmd.CommandText = "EXEC sys.sp_set_session_context @key = N'CentreId', @value = @v, @read_only = 1;";
            Add(cmd, c);
        }
        else if (scope.AssessorId is { } a)
        {
            cmd.CommandText = "EXEC sys.sp_set_session_context @key = N'AssessorId', @value = @v, @read_only = 1;";
            Add(cmd, a);
        }
        else
        {
            cmd.Dispose();
            return null;
        }
        return cmd;

        static void Add(DbCommand cmd, Guid value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@v";
            p.Value = value;
            cmd.Parameters.Add(p);
        }
    }
}

public sealed class AssessDb(DbContextOptions<AssessDb> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<MagicLink> MagicLinks => Set<MagicLink>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<Centre> Centres => Set<Centre>();
    public DbSet<CentreUser> CentreUsers => Set<CentreUser>();
    public DbSet<CentreConnection> CentreConnections => Set<CentreConnection>();
    public DbSet<Assessor> Assessors => Set<Assessor>();
    public DbSet<StoredFile> Files => Set<StoredFile>();
    public DbSet<Qualification> Qualifications => Set<Qualification>();
    public DbSet<ComplianceDocument> ComplianceDocuments => Set<ComplianceDocument>();
    public DbSet<RegisterEntry> Register => Set<RegisterEntry>();
    public DbSet<AssessorSkill> AssessorSkills => Set<AssessorSkill>();
    public DbSet<Verification> Verifications => Set<Verification>();
    public DbSet<ProblemReport> ProblemReports => Set<ProblemReport>();
    public DbSet<AccountLink> AccountLinks => Set<AccountLink>();
    public DbSet<Price> Prices => Set<Price>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<DiscountCode> DiscountCodes => Set<DiscountCode>();
    public DbSet<DiscountUse> DiscountUses => Set<DiscountUse>();
    public DbSet<SubscriptionPayment> SubscriptionPayments => Set<SubscriptionPayment>();
    public DbSet<PendingCheckout> PendingCheckouts => Set<PendingCheckout>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingEvidence> BookingEvidence => Set<BookingEvidence>();
    public DbSet<BookingDocument> BookingDocuments => Set<BookingDocument>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<QuoteLine> QuoteLines => Set<QuoteLine>();
    public DbSet<BookingResult> BookingResults => Set<BookingResult>();
    public DbSet<BookingQuery> BookingQueries => Set<BookingQuery>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<AccessLog> AccessLogs => Set<AccessLog>();
    public DbSet<BookingEvent> BookingEvents => Set<BookingEvent>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<JobLockRow> JobLocks => Set<JobLockRow>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<Dispute> Disputes => Set<Dispute>();
    public DbSet<DisputeStatement> DisputeStatements => Set<DisputeStatement>();
    public DbSet<DisputeInvite> DisputeInvites => Set<DisputeInvite>();
    public DbSet<FreePeriodClaim> FreePeriodClaims => Set<FreePeriodClaim>();
    public DbSet<Referral> Referrals => Set<Referral>();
    public DbSet<RegisterSync> RegisterSyncs => Set<RegisterSync>();
    public DbSet<CustomSkill> CustomSkills => Set<CustomSkill>();
    public DbSet<CentreFavourite> CentreFavourites => Set<CentreFavourite>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageEdit> MessageEdits => Set<MessageEdit>();
    public DbSet<MessageAttachment> MessageAttachments => Set<MessageAttachment>();
    public DbSet<MessageRead> MessageReads => Set<MessageRead>();
    public DbSet<EnquiryBatch> EnquiryBatches => Set<EnquiryBatch>();
    public DbSet<ConversationBlock> ConversationBlocks => Set<ConversationBlock>();
    public DbSet<ConversationMute> ConversationMutes => Set<ConversationMute>();
    public DbSet<MessageReport> MessageReports => Set<MessageReport>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<MessageAlert> MessageAlerts => Set<MessageAlert>();
    public DbSet<PushSubscriptionRow> PushSubscriptions => Set<PushSubscriptionRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("asm");
        b.Entity<Account>().ToTable("Account");
        b.Entity<MagicLink>().ToTable("MagicLink");
        b.Entity<Partner>().ToTable("Partner");
        b.Entity<ApiKey>().ToTable("ApiKey");
        b.Entity<Centre>().ToTable("Centre");
        b.Entity<CentreUser>().ToTable("CentreUser");
        b.Entity<CentreConnection>().ToTable("CentreConnection");
        b.Entity<Assessor>().ToTable("Assessor");
        b.Entity<StoredFile>().ToTable("StoredFile");
        b.Entity<Qualification>().ToTable("Qualification");
        b.Entity<ComplianceDocument>().ToTable("ComplianceDocument");
        b.Entity<RegisterEntry>().ToTable("Register").HasKey(r => new { r.Kind, r.Code });
        b.Entity<AssessorSkill>().ToTable("AssessorSkill").HasKey(s => new { s.AssessorId, s.Kind, s.Code });
        b.Entity<Verification>().ToTable("Verification");
        b.Entity<ProblemReport>().ToTable("ProblemReport");
        b.Entity<AccountLink>().ToTable("AccountLink");
        b.Entity<Price>().ToTable("Price").HasKey(p => p.Item);
        b.Entity<Setting>().ToTable("Setting").HasKey(s => s.Key);
        b.Entity<DiscountCode>().ToTable("DiscountCode").Property(d => d.PercentOff).HasPrecision(5, 2);
        b.Entity<DiscountUse>().ToTable("DiscountUse");
        b.Entity<SubscriptionPayment>().ToTable("SubscriptionPayment");
        b.Entity<PendingCheckout>().ToTable("PendingCheckout");
        // The booking tables have security policies, so EF must not use OUTPUT without INTO.
        b.Entity<Booking>().ToTable("Booking", t => t.UseSqlOutputClause(false));
        b.Entity<BookingEvidence>().ToTable("BookingEvidence", t => t.UseSqlOutputClause(false));
        b.Entity<BookingDocument>().ToTable("BookingDocument", t => t.UseSqlOutputClause(false));
        b.Entity<Quote>(e =>
        {
            e.ToTable("Quote", t => t.UseSqlOutputClause(false));
            e.Property(q => q.VatRate).HasPrecision(5, 4);
            e.Property(q => q.FeePercent).HasPrecision(5, 2);
            e.HasMany(q => q.Lines).WithOne().HasForeignKey(l => l.QuoteId);
        });
        b.Entity<QuoteLine>(e =>
        {
            e.ToTable("QuoteLine", t => t.UseSqlOutputClause(false));
            e.Property(l => l.Quantity).HasPrecision(9, 2);
            e.Property(l => l.ClaimedQuantity).HasPrecision(9, 2);
        });
        b.Entity<BookingResult>(e =>
        {
            e.ToTable("BookingResult", t => t.UseSqlOutputClause(false));
            e.Property(r => r.HoursWorked).HasPrecision(9, 2);
        });
        b.Entity<BookingQuery>().ToTable("BookingQuery", t => t.UseSqlOutputClause(false));
        b.Entity<Rating>().ToTable("Rating", t => t.UseSqlOutputClause(false));
        b.Entity<AccessLog>().ToTable("AccessLog", t => t.UseSqlOutputClause(false));
        b.Entity<BookingEvent>().ToTable("BookingEvent", t => t.UseSqlOutputClause(false));
        b.Entity<Invoice>().ToTable("Invoice", t => t.UseSqlOutputClause(false));
        b.Entity<WebhookDelivery>().ToTable("WebhookDelivery");
        b.Entity<AuditLog>().ToTable("AuditLog");
        b.Entity<JobLockRow>().ToTable("JobLock").HasKey(j => j.Name);
        b.Entity<DataProtectionKey>().ToTable("DataProtectionKey");
        b.Entity<Dispute>(e => { e.ToTable("Dispute", t => t.UseSqlOutputClause(false)); e.Property(x => x.FeeVatRate).HasPrecision(5, 4); });
        b.Entity<DisputeStatement>().ToTable("DisputeStatement", t => t.UseSqlOutputClause(false));
        b.Entity<DisputeInvite>().ToTable("DisputeInvite");
        b.Entity<FreePeriodClaim>().ToTable("FreePeriodClaim");
        b.Entity<Referral>().ToTable("Referral");
        b.Entity<RegisterSync>().ToTable("RegisterSync");
        b.Entity<CustomSkill>().ToTable("CustomSkill");
        b.Entity<CentreFavourite>().ToTable("CentreFavourite", t => t.UseSqlOutputClause(false)).HasKey(f => new { f.CentreId, f.AssessorId });
        // Messaging (database/006): every table but the per-person ones has the booking tables' security policy.
        b.Entity<Assessor>().Property(a => a.ReplyMedianHours).HasPrecision(9, 2);
        b.Entity<Conversation>().ToTable("Conversation", t => t.UseSqlOutputClause(false));
        b.Entity<Message>(e =>
        {
            e.ToTable("Message", t => t.UseSqlOutputClause(false));
            e.Property(m => m.Seq).UseIdentityColumn();
            e.Property(m => m.Seq).Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
        });
        b.Entity<MessageEdit>().ToTable("MessageEdit", t => t.UseSqlOutputClause(false));
        b.Entity<MessageAttachment>().ToTable("MessageAttachment", t => t.UseSqlOutputClause(false));
        b.Entity<MessageRead>().ToTable("MessageRead", t => t.UseSqlOutputClause(false)).HasKey(r => new { r.MessageId, r.AccountId });
        b.Entity<EnquiryBatch>().ToTable("EnquiryBatch", t => t.UseSqlOutputClause(false));
        b.Entity<ConversationBlock>().ToTable("ConversationBlock", t => t.UseSqlOutputClause(false));
        b.Entity<ConversationMute>().ToTable("ConversationMute", t => t.UseSqlOutputClause(false)).HasKey(m => new { m.ConversationId, m.AccountId });
        b.Entity<MessageReport>().ToTable("MessageReport", t => t.UseSqlOutputClause(false));
        b.Entity<NotificationPreference>().ToTable("NotificationPreference").HasKey(p => new { p.AccountId, p.Channel });
        b.Entity<MessageAlert>().ToTable("MessageAlert").HasKey(a => new { a.ConversationId, a.AccountId, a.Channel });
        b.Entity<PushSubscriptionRow>().ToTable("PushSubscription");

        // The foreign keys in database/001, so EF saves rows in the right order (the entities have no navigations).
        void Fk<TDep, TPrin>(System.Linq.Expressions.Expression<Func<TDep, object?>> key) where TDep : class where TPrin : class =>
            b.Entity<TDep>().HasOne<TPrin>().WithMany().HasForeignKey(key).OnDelete(DeleteBehavior.NoAction);
        Fk<MagicLink, Account>(x => x.AccountId);
        Fk<ApiKey, Partner>(x => x.PartnerId);
        Fk<CentreUser, Centre>(x => x.CentreId);
        Fk<CentreUser, Account>(x => x.AccountId);
        Fk<CentreConnection, Centre>(x => x.CentreId);
        Fk<CentreConnection, Partner>(x => x.PartnerId);
        Fk<Assessor, Account>(x => x.AccountId);
        Fk<Qualification, Assessor>(x => x.AssessorId);
        Fk<Qualification, StoredFile>(x => x.FileId);
        Fk<ComplianceDocument, Assessor>(x => x.AssessorId);
        Fk<ComplianceDocument, StoredFile>(x => x.FileId);
        Fk<AssessorSkill, Assessor>(x => x.AssessorId);
        b.Entity<AssessorSkill>().HasOne<RegisterEntry>().WithMany().HasForeignKey(s => new { s.Kind, s.Code }).OnDelete(DeleteBehavior.NoAction);
        Fk<Verification, Assessor>(x => x.AssessorId);
        Fk<Verification, Centre>(x => x.CentreId);
        Fk<ProblemReport, Assessor>(x => x.AssessorId);
        Fk<ProblemReport, Centre>(x => x.CentreId);
        Fk<AccountLink, Assessor>(x => x.AssessorId);
        Fk<AccountLink, Partner>(x => x.PartnerId);
        Fk<DiscountUse, DiscountCode>(x => x.DiscountCodeId);
        Fk<DiscountUse, Assessor>(x => x.AssessorId);
        Fk<SubscriptionPayment, Assessor>(x => x.AssessorId);
        Fk<Booking, Centre>(x => x.CentreId);
        Fk<Booking, Assessor>(x => x.AssessorId);
        Fk<Booking, Partner>(x => x.PartnerId);
        Fk<BookingEvidence, Booking>(x => x.BookingId);
        Fk<BookingDocument, Booking>(x => x.BookingId);
        Fk<BookingDocument, StoredFile>(x => x.FileId);
        Fk<Quote, Booking>(x => x.BookingId);
        Fk<BookingResult, Booking>(x => x.BookingId);
        Fk<BookingQuery, Booking>(x => x.BookingId);
        Fk<Rating, Booking>(x => x.BookingId);
        Fk<BookingEvent, Booking>(x => x.BookingId);
        Fk<Invoice, Booking>(x => x.BookingId);
        Fk<WebhookDelivery, Partner>(x => x.PartnerId);
        Fk<Dispute, Booking>(x => x.BookingId);
        Fk<Dispute, Assessor>(x => x.ReviewerId);
        Fk<DisputeStatement, Dispute>(x => x.DisputeId);
        Fk<DisputeInvite, Dispute>(x => x.DisputeId);
        Fk<DisputeInvite, Assessor>(x => x.ReviewerId);
        Fk<FreePeriodClaim, Assessor>(x => x.AssessorId);
        b.Entity<Referral>().HasOne<Assessor>().WithMany().HasForeignKey(x => x.ReferrerId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<Referral>().HasOne<Assessor>().WithMany().HasForeignKey(x => x.ReferredId).OnDelete(DeleteBehavior.NoAction);
        Fk<CustomSkill, Assessor>(x => x.AssessorId);
        Fk<CentreFavourite, Centre>(x => x.CentreId);
        Fk<CentreFavourite, Assessor>(x => x.AssessorId);
        Fk<Conversation, Centre>(x => x.CentreId);
        Fk<Conversation, Assessor>(x => x.AssessorId);
        Fk<Conversation, Booking>(x => x.BookingId);
        Fk<Message, Conversation>(x => x.ConversationId);
        Fk<MessageEdit, Message>(x => x.MessageId);
        Fk<MessageAttachment, Message>(x => x.MessageId);
        Fk<MessageAttachment, StoredFile>(x => x.FileId);
        Fk<MessageRead, Message>(x => x.MessageId);
        Fk<ConversationMute, Conversation>(x => x.ConversationId);
        Fk<MessageReport, Message>(x => x.MessageId);
        Fk<MessageAlert, Conversation>(x => x.ConversationId);
        Fk<PushSubscriptionRow, Account>(x => x.AccountId);
        Fk<NotificationPreference, Account>(x => x.AccountId);
    }
}
