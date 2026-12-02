/*
    Ecordia Assess base schema (freelance assessor marketplace, spec "Ecordia Freelance Assessor Marketplace – Outline
    Spec", 2 Dec 2026).

    The marketplace holds assessor accounts and profiles, subscriptions, search, quotes, bookings, ratings and Stripe
    payments and payouts. Learner evidence is never copied here: it stays in the e-portfolio (Ecordia or a partner),
    which this system reaches only by ids, booking details and status updates.

    Isolation is enforced in the database as well as the app. Each SQL connection is stamped (read-only) with one of:
        SESSION_CONTEXT(N'CentreId')   - a centre user working for one centre
        SESSION_CONTEXT(N'AssessorId') - a freelance assessor working in their own portal
        SESSION_CONTEXT(N'Platform')   - background jobs, the partner API (which checks the centre itself) and Ecordia's
                                         platform team (audited)
    The sec.BookingIsolation policy filters every booking table against them, so a centre can never read another
    centre's bookings and an assessor only ever sees bookings made with them.

    Later changes go in database/0NN_*.sql, add-only, applied in name order by update-db.ps1.
*/

IF SCHEMA_ID(N'asm') IS NULL EXEC (N'CREATE SCHEMA asm');
GO
IF SCHEMA_ID(N'sec') IS NULL EXEC (N'CREATE SCHEMA sec');
GO

-- ---------------------------------------------------------------------------------------------------------------
-- People and sign-in
-- ---------------------------------------------------------------------------------------------------------------

-- A person who can sign in (by emailed link). One account can be an assessor and a member of several centres.
CREATE TABLE asm.Account (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Account PRIMARY KEY,
    Email           nvarchar(320)    NOT NULL,
    FirstName       nvarchar(100)    NULL,
    LastName        nvarchar(100)    NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Account_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_Account_Email ON asm.Account (Email);

CREATE TABLE asm.MagicLink (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_MagicLink PRIMARY KEY,
    AccountId       uniqueidentifier NOT NULL CONSTRAINT FK_MagicLink_Account REFERENCES asm.Account (Id) ON DELETE CASCADE,
    TokenHash       varchar(100)     NOT NULL,
    ExpiresUtc      datetime2(3)     NOT NULL,
    UsedUtc         datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_MagicLink_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_MagicLink_Token ON asm.MagicLink (TokenHash);

-- Sign-in cookie keys, shared by every copy of the portal so an update signs nobody out.
CREATE TABLE asm.DataProtectionKey (
    Id              int IDENTITY     NOT NULL CONSTRAINT PK_DataProtectionKey PRIMARY KEY,
    FriendlyName    nvarchar(400)    NULL,
    Xml             nvarchar(max)    NULL
);

-- ---------------------------------------------------------------------------------------------------------------
-- Partners (e-portfolio systems: Ecordia first) and their API keys
-- ---------------------------------------------------------------------------------------------------------------

CREATE TABLE asm.Partner (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Partner PRIMARY KEY,
    Name            nvarchar(200)    NOT NULL,
    -- Where booking events are posted (signed with WebhookSecret), and the secret evidence links are signed with.
    WebhookUrl      nvarchar(500)    NULL,
    WebhookSecret   varchar(100)     NOT NULL,
    -- The partner's page an assessor's linked centre account opens at, {externalUserId} filled in.
    LaunchUrl       nvarchar(500)    NULL,
    DpaAcceptedUtc  datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Partner_Created DEFAULT SYSUTCDATETIME()
);

CREATE TABLE asm.ApiKey (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_ApiKey PRIMARY KEY,
    PartnerId       uniqueidentifier NOT NULL CONSTRAINT FK_ApiKey_Partner REFERENCES asm.Partner (Id),
    Name            nvarchar(200)    NOT NULL,
    Prefix          varchar(20)      NOT NULL,
    KeyHash         varchar(100)     NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_ApiKey_Created DEFAULT SYSUTCDATETIME(),
    LastUsedUtc     datetime2(3)     NULL,
    RevokedUtc      datetime2(3)     NULL
);
CREATE UNIQUE INDEX UQ_ApiKey_Hash ON asm.ApiKey (KeyHash);

-- ---------------------------------------------------------------------------------------------------------------
-- Centres (training providers that book assessors)
-- ---------------------------------------------------------------------------------------------------------------

CREATE TABLE asm.Centre (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Centre PRIMARY KEY,
    Name            nvarchar(200)    NOT NULL,
    -- What kind of centre: shown on an assessor's profile when it verifies them.
    Kind            varchar(30)      NOT NULL CONSTRAINT CK_Centre_Kind
                        CHECK (Kind IN ('college', 'training_provider', 'employer_provider', 'school', 'university', 'other')),
    Ukprn           varchar(8)       NULL,
    Postcode        nvarchar(10)     NULL,
    StripeCustomerId varchar(100)    NULL,
    -- The card saved at the centre's first payment, for raising a hold without asking again.
    PaymentMethodId varchar(100)     NULL,
    MarketplaceTermsAcceptedUtc datetime2(3) NULL,
    SuspendedUtc    datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Centre_Created DEFAULT SYSUTCDATETIME()
);

CREATE TABLE asm.CentreUser (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_CentreUser PRIMARY KEY,
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_CentreUser_Centre REFERENCES asm.Centre (Id),
    AccountId       uniqueidentifier NOT NULL CONSTRAINT FK_CentreUser_Account REFERENCES asm.Account (Id),
    -- admin: everything, including team, connections and paying; booker: searches, books and reviews work.
    Role            varchar(20)      NOT NULL CONSTRAINT CK_CentreUser_Role CHECK (Role IN ('admin', 'booker')),
    Status          varchar(20)      NOT NULL CONSTRAINT CK_CentreUser_Status CHECK (Status IN ('active', 'removed')),
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_CentreUser_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_CentreUser ON asm.CentreUser (CentreId, AccountId);
CREATE INDEX IX_CentreUser_Account ON asm.CentreUser (AccountId) WHERE Status = 'active';

-- A centre's authorised connection with a partner e-portfolio system: the partner acts for the centre only once the
-- centre's admin has given it a connection code from the portal.
CREATE TABLE asm.CentreConnection (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_CentreConnection PRIMARY KEY,
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_CentreConnection_Centre REFERENCES asm.Centre (Id),
    PartnerId       uniqueidentifier NULL CONSTRAINT FK_CentreConnection_Partner REFERENCES asm.Partner (Id),
    ExternalCentreId nvarchar(200)   NULL,
    CodeHash        varchar(100)     NULL,
    CodeExpiresUtc  datetime2(3)     NULL,
    ConnectedUtc    datetime2(3)     NULL,
    RevokedUtc      datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_CentreConnection_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_CentreConnection_External ON asm.CentreConnection (PartnerId, ExternalCentreId) WHERE ConnectedUtc IS NOT NULL AND RevokedUtc IS NULL;

-- ---------------------------------------------------------------------------------------------------------------
-- Freelance assessors
-- ---------------------------------------------------------------------------------------------------------------

CREATE TABLE asm.Assessor (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Assessor PRIMARY KEY,
    AccountId       uniqueidentifier NOT NULL CONSTRAINT FK_Assessor_Account REFERENCES asm.Account (Id),
    DisplayName     nvarchar(200)    NOT NULL,
    Headline        nvarchar(200)    NULL,
    Bio             nvarchar(4000)   NULL,
    -- Contact details stay hidden from centres until a booking is confirmed.
    Phone           nvarchar(40)     NULL,
    ContactEmail    nvarchar(320)    NULL,
    Postcode        nvarchar(10)     NULL,
    TravelMiles     int              NULL,
    Remote          bit              NOT NULL CONSTRAINT DF_Assessor_Remote DEFAULT 1,
    InPerson        bit              NOT NULL CONSTRAINT DF_Assessor_InPerson DEFAULT 0,
    -- Rates in pence, before any VAT. Either or both of hourly and per-assessment.
    HourlyPence     int              NULL,
    PerAssessmentPence int           NULL,
    MileagePence    int              NULL,
    TravelHourPence int              NULL,
    DayPence        int              NULL,
    HalfDayPence    int              NULL,
    VatNumber       varchar(20)      NULL,
    -- How many bookings they'll take on at once (null: not said), and anything about when they're free.
    Capacity        int              NULL,
    Availability    nvarchar(500)    NULL,
    -- listed: shown in search. unpaid: signed up, not paid. paused: they've hidden themselves. ended: subscription
    -- ended. suspended: by Ecordia after a problem report.
    Status          varchar(20)      NOT NULL CONSTRAINT CK_Assessor_Status
                        CHECK (Status IN ('unpaid', 'listed', 'paused', 'ended', 'suspended')),
    SuspendedReason nvarchar(500)    NULL,
    -- The first centre to check their credentials: its kind, and when. Later confirmations are counted.
    VerifiedUtc     datetime2(3)     NULL,
    VerifiedByKind  varchar(30)      NULL,
    VerifiedCount   int              NOT NULL CONSTRAINT DF_Assessor_VerifiedCount DEFAULT 0,
    BadgeSuspendedUtc datetime2(3)   NULL,
    TermsAcceptedUtc datetime2(3)    NULL,
    DpaAcceptedUtc  datetime2(3)     NULL,
    -- Subscription (Stripe) or arranged by Ecordia (paid another way, e.g. invoice) until a date.
    StripeCustomerId varchar(100)    NULL,
    SubscriptionId  varchar(100)     NULL,
    SubscriptionItem varchar(40)     NULL,
    SubscriptionStatus varchar(30)   NULL,
    PaidUntilUtc    datetime2(3)     NULL,
    CancelAtPeriodEnd bit            NOT NULL CONSTRAINT DF_Assessor_CancelAtEnd DEFAULT 0,
    ArrangedUntil   date             NULL,
    ArrangedNote    nvarchar(300)    NULL,
    RenewalReminderForUtc datetime2(3) NULL,
    DiscountCodeId  uniqueidentifier NULL,
    -- Payouts by Stripe Connect.
    ConnectAccountId varchar(100)    NULL,
    PayoutsReady    bit              NOT NULL CONSTRAINT DF_Assessor_PayoutsReady DEFAULT 0,
    -- A short-lived code a centre account in a partner system enters to link itself (account linking).
    LinkCodeHash    varchar(100)     NULL,
    LinkCodeExpiresUtc datetime2(3)  NULL,
    RatingCount     int              NOT NULL CONSTRAINT DF_Assessor_RatingCount DEFAULT 0,
    RatingTotal     int              NOT NULL CONSTRAINT DF_Assessor_RatingTotal DEFAULT 0,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Assessor_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_Assessor_Account ON asm.Assessor (AccountId);
CREATE INDEX IX_Assessor_Status ON asm.Assessor (Status);

-- Files assessors and centres upload: certificates, compliance documents, receipts, guidance. Kept in the database
-- for now; never learner evidence.
CREATE TABLE asm.StoredFile (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_StoredFile PRIMARY KEY,
    AssessorId      uniqueidentifier NULL,
    CentreId        uniqueidentifier NULL,
    FileName        nvarchar(260)    NOT NULL,
    ContentType     varchar(100)     NOT NULL,
    Size            int              NOT NULL,
    Sha256          varchar(64)      NOT NULL,
    Bytes           varbinary(max)   NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_StoredFile_Created DEFAULT SYSUTCDATETIME()
);

CREATE TABLE asm.Qualification (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Qualification PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_Qualification_Assessor REFERENCES asm.Assessor (Id) ON DELETE CASCADE,
    Kind            varchar(20)      NOT NULL,   -- cava, taqa, a1, d32, iqa, other
    Title           nvarchar(200)    NOT NULL,
    AwardedOn       date             NULL,
    FileId          uniqueidentifier NULL CONSTRAINT FK_Qualification_File REFERENCES asm.StoredFile (Id),
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Qualification_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_Qualification_Assessor ON asm.Qualification (AssessorId);

-- Insurance, DBS, occupational competence and CPD, each with an expiry date.
CREATE TABLE asm.ComplianceDocument (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_ComplianceDocument PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_ComplianceDocument_Assessor REFERENCES asm.Assessor (Id) ON DELETE CASCADE,
    Kind            varchar(30)      NOT NULL CONSTRAINT CK_ComplianceDocument_Kind
                        CHECK (Kind IN ('insurance', 'dbs', 'occupational_competence', 'cpd')),
    Title           nvarchar(200)    NOT NULL,
    ExpiresOn       date             NULL,
    FileId          uniqueidentifier NULL CONSTRAINT FK_ComplianceDocument_File REFERENCES asm.StoredFile (Id),
    ReminderSentFor date             NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_ComplianceDocument_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_ComplianceDocument_Expiry ON asm.ComplianceDocument (ExpiresOn);

-- The national registers: learning aims (LARS) and apprenticeship standards (Skills England / IfATE). Imported on the
-- platform pages; a starter set is seeded in 002.
CREATE TABLE asm.Register (
    Kind            varchar(10)      NOT NULL CONSTRAINT CK_Register_Kind CHECK (Kind IN ('aim', 'standard')),
    Code            varchar(20)      NOT NULL,
    Title           nvarchar(300)    NOT NULL,
    Level           varchar(10)      NULL,
    Retired         bit              NOT NULL CONSTRAINT DF_Register_Retired DEFAULT 0,
    CONSTRAINT PK_Register PRIMARY KEY (Kind, Code)
);

CREATE TABLE asm.AssessorSkill (
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_AssessorSkill_Assessor REFERENCES asm.Assessor (Id) ON DELETE CASCADE,
    Kind            varchar(10)      NOT NULL,
    Code            varchar(20)      NOT NULL,
    CONSTRAINT PK_AssessorSkill PRIMARY KEY (AssessorId, Kind, Code),
    CONSTRAINT FK_AssessorSkill_Register FOREIGN KEY (Kind, Code) REFERENCES asm.Register (Kind, Code)
);
CREATE INDEX IX_AssessorSkill_Code ON asm.AssessorSkill (Kind, Code) INCLUDE (AssessorId);

-- Centres that checked an assessor's credentials (the first one made them Verified).
CREATE TABLE asm.Verification (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Verification PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_Verification_Assessor REFERENCES asm.Assessor (Id),
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_Verification_Centre REFERENCES asm.Centre (Id),
    AccountId       uniqueidentifier NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Verification_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_Verification ON asm.Verification (AssessorId, CentreId);

-- A centre's report of a problem with an assessor; Ecordia can suspend the badge or the whole profile quickly.
CREATE TABLE asm.ProblemReport (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_ProblemReport PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_ProblemReport_Assessor REFERENCES asm.Assessor (Id),
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_ProblemReport_Centre REFERENCES asm.Centre (Id),
    AccountId       uniqueidentifier NOT NULL,
    Reason          varchar(30)      NOT NULL,
    Detail          nvarchar(2000)   NOT NULL,
    Status          varchar(20)      NOT NULL CONSTRAINT CK_ProblemReport_Status CHECK (Status IN ('open', 'actioned', 'closed')),
    Outcome         nvarchar(1000)   NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_ProblemReport_Created DEFAULT SYSUTCDATETIME(),
    ClosedUtc       datetime2(3)     NULL
);

-- An assessor's own centre accounts in a partner system (for example their Ecordia account at Centre A), linked once
-- they've proved it's theirs. Removing one never touches the freelance account.
CREATE TABLE asm.AccountLink (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_AccountLink PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_AccountLink_Assessor REFERENCES asm.Assessor (Id) ON DELETE CASCADE,
    PartnerId       uniqueidentifier NOT NULL CONSTRAINT FK_AccountLink_Partner REFERENCES asm.Partner (Id),
    ExternalUserId  nvarchar(200)    NOT NULL,
    Label           nvarchar(200)    NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_AccountLink_Created DEFAULT SYSUTCDATETIME(),
    RemovedUtc      datetime2(3)     NULL
);
CREATE UNIQUE INDEX UQ_AccountLink ON asm.AccountLink (PartnerId, ExternalUserId) WHERE RemovedUtc IS NULL;

-- ---------------------------------------------------------------------------------------------------------------
-- Prices, booking fee, time limits and discount codes (system admins change these at any time)
-- ---------------------------------------------------------------------------------------------------------------

CREATE TABLE asm.Price (
    Item            varchar(40)      NOT NULL CONSTRAINT PK_Price PRIMARY KEY,
    Name            nvarchar(200)    NOT NULL,
    Interval        varchar(10)      NOT NULL CONSTRAINT CK_Price_Interval CHECK (Interval IN ('month', 'year')),
    -- Before VAT. Null: no price set yet, so it can't be bought.
    AmountPence     int              NULL,
    StripeProductId varchar(100)     NULL,
    StripePriceId   varchar(100)     NULL,
    StripePriceAmount int            NULL,
    UpdatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Price_Updated DEFAULT SYSUTCDATETIME(),
    UpdatedBy       nvarchar(320)    NULL
);

-- Booking fee and time limits: one row per setting.
CREATE TABLE asm.Setting (
    [Key]           varchar(60)      NOT NULL CONSTRAINT PK_Setting PRIMARY KEY,
    Value           nvarchar(200)    NOT NULL,
    UpdatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Setting_Updated DEFAULT SYSUTCDATETIME(),
    UpdatedBy       nvarchar(320)    NULL
);

CREATE TABLE asm.DiscountCode (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_DiscountCode PRIMARY KEY,
    Code            varchar(40)      NOT NULL,
    Description     nvarchar(300)    NULL,
    PercentOff      decimal(5,2)     NULL,
    AmountOffPence  int              NULL,
    -- Empty: every item. Otherwise a comma list of Price.Item.
    AppliesTo       varchar(400)     NOT NULL CONSTRAINT DF_DiscountCode_AppliesTo DEFAULT '',
    -- once: first payment; forever: every payment; repeating: the first Years years.
    Duration        varchar(10)      NOT NULL CONSTRAINT CK_DiscountCode_Duration CHECK (Duration IN ('once', 'forever', 'repeating')),
    Years           int              NULL,
    EndsOn          date             NULL,
    MaxUses         int              NULL,
    Active          bit              NOT NULL CONSTRAINT DF_DiscountCode_Active DEFAULT 1,
    StripeCouponId  varchar(100)     NULL,
    StripePromotionCodeId varchar(100) NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_DiscountCode_Created DEFAULT SYSUTCDATETIME(),
    CreatedBy       nvarchar(320)    NULL
);
CREATE UNIQUE INDEX UQ_DiscountCode_Code ON asm.DiscountCode (Code);

CREATE TABLE asm.DiscountUse (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_DiscountUse PRIMARY KEY,
    DiscountCodeId  uniqueidentifier NOT NULL CONSTRAINT FK_DiscountUse_Code REFERENCES asm.DiscountCode (Id),
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_DiscountUse_Assessor REFERENCES asm.Assessor (Id),
    Item            varchar(40)      NOT NULL,
    OffPence        int              NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_DiscountUse_Created DEFAULT SYSUTCDATETIME()
);

-- Payments read back from Stripe for assessors' subscriptions (and failures).
CREATE TABLE asm.SubscriptionPayment (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_SubscriptionPayment PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_SubscriptionPayment_Assessor REFERENCES asm.Assessor (Id),
    StripeInvoiceId varchar(100)     NOT NULL,
    Item            varchar(40)      NULL,
    BeforeVatPence  int              NOT NULL,
    DiscountPence   int              NOT NULL,
    VatPence        int              NOT NULL,
    TotalPence      int              NOT NULL,
    Status          varchar(20)      NOT NULL,   -- paid, failed
    InvoiceUrl      nvarchar(500)    NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_SubscriptionPayment_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_SubscriptionPayment_Invoice ON asm.SubscriptionPayment (StripeInvoiceId, Status);

-- A sign-up or subscription checkout waiting at Stripe.
CREATE TABLE asm.PendingCheckout (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_PendingCheckout PRIMARY KEY,
    Kind            varchar(20)      NOT NULL,   -- subscription, hold
    AssessorId      uniqueidentifier NULL,
    BookingId       uniqueidentifier NULL,
    Item            varchar(40)      NULL,
    DiscountCodeId  uniqueidentifier NULL,
    StripeSessionId varchar(200)     NULL,
    CompletedUtc    datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_PendingCheckout_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_PendingCheckout_Session ON asm.PendingCheckout (StripeSessionId);

-- ---------------------------------------------------------------------------------------------------------------
-- Bookings (row-level security below). Every booking table carries CentreId and AssessorId.
-- ---------------------------------------------------------------------------------------------------------------

CREATE TABLE asm.Booking (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Booking PRIMARY KEY,
    Reference       varchar(12)      NOT NULL,
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_Booking_Centre REFERENCES asm.Centre (Id),
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_Booking_Assessor REFERENCES asm.Assessor (Id),
    RequestedBy     uniqueidentifier NULL,       -- the centre user's account (null when a partner sent it for a user it named)
    RequestedByName nvarchar(200)    NOT NULL,
    -- Sent through a partner's API (the e-portfolio): its id and its own reference.
    PartnerId       uniqueidentifier NULL CONSTRAINT FK_Booking_Partner REFERENCES asm.Partner (Id),
    ExternalRef     nvarchar(200)    NULL,
    Status          varchar(20)      NOT NULL CONSTRAINT CK_Booking_Status CHECK (Status IN (
                        'requested', 'quoted', 'declined', 'lapsed', 'withdrawn', 'approved', 'in_progress',
                        'change_requested', 'submitted', 'fix_requested', 'completed', 'refunded', 'cancelled',
                        'cancel_claim')),
    Title           nvarchar(200)    NOT NULL,
    Details         nvarchar(4000)   NULL,
    SkillKind       varchar(10)      NULL,
    SkillCode       varchar(20)      NULL,
    Mode            varchar(10)      NOT NULL CONSTRAINT CK_Booking_Mode CHECK (Mode IN ('remote', 'in_person')),
    Location        nvarchar(300)    NULL,
    WantedBy        date             NULL,
    LearnerCount    int              NOT NULL CONSTRAINT DF_Booking_Learners DEFAULT 1,
    -- What the assessor may add to the learner's portfolio: none, or a comma list of evidence types ('' = any).
    AllowAdding     bit              NOT NULL CONSTRAINT DF_Booking_AllowAdding DEFAULT 0,
    AddTypes        varchar(300)     NOT NULL CONSTRAINT DF_Booking_AddTypes DEFAULT '',
    RespondByUtc    datetime2(3)     NOT NULL,
    DeclineReason   nvarchar(500)    NULL,
    GuidanceConfirmedUtc datetime2(3) NULL,
    ApprovedUtc     datetime2(3)     NULL,
    StartedUtc      datetime2(3)     NULL,
    SubmittedUtc    datetime2(3)     NULL,
    ReviewEndsUtc   datetime2(3)     NULL,
    FixDueUtc       datetime2(3)     NULL,
    AccessEndsUtc   datetime2(3)     NULL,
    ClosedUtc       datetime2(3)     NULL,
    -- Money, in pence. Hold: what's held on the card now. Captured: what was finally taken.
    PaymentIntentId varchar(100)     NULL,
    HoldPence       int              NULL,
    HoldPlacedUtc   datetime2(3)     NULL,
    CapturedPence   int              NULL,
    FeeTakenPence   int              NULL,
    CancelledBy     varchar(20)      NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Booking_Created DEFAULT SYSUTCDATETIME(),
    UpdatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Booking_Updated DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_Booking_Reference ON asm.Booking (Reference);
CREATE INDEX IX_Booking_Centre ON asm.Booking (CentreId, Status);
CREATE INDEX IX_Booking_Assessor ON asm.Booking (AssessorId, Status);
CREATE INDEX IX_Booking_Due ON asm.Booking (Status, RespondByUtc) INCLUDE (ReviewEndsUtc, FixDueUtc);
CREATE UNIQUE INDEX UQ_Booking_External ON asm.Booking (PartnerId, ExternalRef) WHERE PartnerId IS NOT NULL AND ExternalRef IS NOT NULL;

-- The learner evidence chosen for the booking: only ids, a title and the partner's view link. Never the evidence.
CREATE TABLE asm.BookingEvidence (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_BookingEvidence PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_BookingEvidence_Booking REFERENCES asm.Booking (Id) ON DELETE CASCADE,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    ExternalId      nvarchar(200)    NULL,
    LearnerRef      nvarchar(200)    NULL,
    Title           nvarchar(300)    NOT NULL,
    ViewUrl         nvarchar(1000)   NULL,
    SortOrder       int              NOT NULL
);
CREATE INDEX IX_BookingEvidence_Booking ON asm.BookingEvidence (BookingId);

-- The centre's guidance, assessment strategy and standardisation records attached to a booking.
CREATE TABLE asm.BookingDocument (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_BookingDocument PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_BookingDocument_Booking REFERENCES asm.Booking (Id) ON DELETE CASCADE,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    Kind            varchar(20)      NOT NULL CONSTRAINT CK_BookingDocument_Kind CHECK (Kind IN ('guidance', 'strategy', 'standardisation', 'receipt')),
    Title           nvarchar(300)    NOT NULL,
    FileId          uniqueidentifier NOT NULL CONSTRAINT FK_BookingDocument_File REFERENCES asm.StoredFile (Id),
    QuoteLineId     uniqueidentifier NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_BookingDocument_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_BookingDocument_Booking ON asm.BookingDocument (BookingId);

-- A quote, or a quote change (a later version). Lines hold the fee and each expense.
CREATE TABLE asm.Quote (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Quote PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_Quote_Booking REFERENCES asm.Booking (Id) ON DELETE CASCADE,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    Version         int              NOT NULL,
    Status          varchar(20)      NOT NULL CONSTRAINT CK_Quote_Status CHECK (Status IN ('sent', 'approved', 'replaced', 'refused')),
    Note            nvarchar(2000)   NULL,
    Reason          nvarchar(1000)   NULL,      -- why a quote change is needed
    VatRate         decimal(5,4)     NOT NULL,  -- 0 when the assessor isn't VAT-registered
    VatNumber       varchar(20)      NULL,
    SubtotalPence   int              NOT NULL,
    VatPence        int              NOT NULL,
    TotalPence      int              NOT NULL,
    FeePence        int              NOT NULL,
    FeeVatPence     int              NOT NULL,
    HoldPence       int              NOT NULL,
    FeePercent      decimal(5,2)     NOT NULL,
    FeeMinimumPence int              NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Quote_Created DEFAULT SYSUTCDATETIME(),
    DecidedUtc      datetime2(3)     NULL
);
CREATE UNIQUE INDEX UQ_Quote_Version ON asm.Quote (BookingId, Version);

CREATE TABLE asm.QuoteLine (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_QuoteLine PRIMARY KEY,
    QuoteId         uniqueidentifier NOT NULL CONSTRAINT FK_QuoteLine_Quote REFERENCES asm.Quote (Id) ON DELETE CASCADE,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    Kind            varchar(20)      NOT NULL,   -- hourly, per_assessment, mileage, travel_time, day, half_day, expense
    Label           nvarchar(200)    NOT NULL,
    Quantity        decimal(9,2)     NOT NULL,
    UnitPence       int              NOT NULL,
    AmountPence     int              NOT NULL,
    -- What the assessor finally claimed (on submission), and whether it's paid.
    ClaimedQuantity decimal(9,2)     NULL,
    ClaimedPence    int              NULL,
    SortOrder       int              NOT NULL
);
CREATE INDEX IX_QuoteLine_Quote ON asm.QuoteLine (QuoteId);

-- The assessor's decision and feedback (sent back to the learner's portfolio), and the centre's review.
CREATE TABLE asm.BookingResult (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_BookingResult PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_BookingResult_Booking REFERENCES asm.Booking (Id) ON DELETE CASCADE,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    Round           int              NOT NULL,   -- 1, then 2 after a fix
    Decision        varchar(20)      NOT NULL CONSTRAINT CK_BookingResult_Decision CHECK (Decision IN ('competent', 'not_yet', 'referred', 'partial')),
    Feedback        nvarchar(max)    NOT NULL,
    HoursWorked     decimal(9,2)     NULL,
    ClaimPence      int              NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_BookingResult_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_BookingResult_Round ON asm.BookingResult (BookingId, Round);

-- A centre's query of submitted work: quality grounds only, with a reason.
CREATE TABLE asm.BookingQuery (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_BookingQuery PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_BookingQuery_Booking REFERENCES asm.Booking (Id) ON DELETE CASCADE,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    Ground          varchar(30)      NOT NULL,
    Detail          nvarchar(2000)   NOT NULL,
    RaisedBy        uniqueidentifier NULL,
    Outcome         varchar(20)      NULL,       -- fixed (paid in full), not_fixed (refunded)
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_BookingQuery_Created DEFAULT SYSUTCDATETIME(),
    ClosedUtc       datetime2(3)     NULL
);

CREATE TABLE asm.Rating (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Rating PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_Rating_Booking REFERENCES asm.Booking (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    [From]          varchar(10)      NOT NULL CONSTRAINT CK_Rating_From CHECK ([From] IN ('centre', 'assessor')),
    Stars           tinyint          NOT NULL CONSTRAINT CK_Rating_Stars CHECK (Stars BETWEEN 1 AND 5),
    Comment         nvarchar(1000)   NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Rating_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_Rating ON asm.Rating (BookingId, [From]);

-- Every time someone opens a booking's evidence, guidance or receipts.
CREATE TABLE asm.AccessLog (
    Id              bigint IDENTITY  NOT NULL CONSTRAINT PK_AccessLog PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    AccountId       uniqueidentifier NULL,
    What            varchar(30)      NOT NULL,
    ItemId          uniqueidentifier NULL,
    Ip              varchar(64)      NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_AccessLog_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_AccessLog_Booking ON asm.AccessLog (BookingId);

-- What happened to a booking, in order, for both sides to see.
CREATE TABLE asm.BookingEvent (
    Id              bigint IDENTITY  NOT NULL CONSTRAINT PK_BookingEvent PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_BookingEvent_Booking REFERENCES asm.Booking (Id) ON DELETE CASCADE,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    Type            varchar(40)      NOT NULL,
    Text            nvarchar(1000)   NOT NULL,
    Actor           nvarchar(320)    NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_BookingEvent_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_BookingEvent_Booking ON asm.BookingEvent (BookingId);

-- Invoices made automatically when a booking is paid: assessor -> centre for the work, Ecordia -> centre for the fee.
CREATE TABLE asm.Invoice (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Invoice PRIMARY KEY,
    Number          varchar(20)      NOT NULL,
    Kind            varchar(20)      NOT NULL CONSTRAINT CK_Invoice_Kind CHECK (Kind IN ('work', 'booking_fee')),
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_Invoice_Booking REFERENCES asm.Booking (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    FromName        nvarchar(200)    NOT NULL,
    FromVatNumber   varchar(20)      NULL,
    ToName          nvarchar(200)    NOT NULL,
    BeforeVatPence  int              NOT NULL,
    VatPence        int              NOT NULL,
    TotalPence      int              NOT NULL,
    LinesJson       nvarchar(max)    NOT NULL,
    IssuedUtc       datetime2(3)     NOT NULL
);
CREATE UNIQUE INDEX UQ_Invoice_Number ON asm.Invoice (Number);
CREATE INDEX IX_Invoice_Booking ON asm.Invoice (BookingId);
CREATE SEQUENCE asm.InvoiceNumber AS int START WITH 1001;
GO

-- ---------------------------------------------------------------------------------------------------------------
-- Webhooks to partners (outbox, delivered by the jobs) and the audit trail
-- ---------------------------------------------------------------------------------------------------------------

CREATE TABLE asm.WebhookDelivery (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_WebhookDelivery PRIMARY KEY,
    PartnerId       uniqueidentifier NOT NULL CONSTRAINT FK_WebhookDelivery_Partner REFERENCES asm.Partner (Id),
    BookingId       uniqueidentifier NULL,
    EventType       varchar(60)      NOT NULL,
    Payload         nvarchar(max)    NOT NULL,
    Attempts        int              NOT NULL CONSTRAINT DF_WebhookDelivery_Attempts DEFAULT 0,
    NextAttemptUtc  datetime2(3)     NOT NULL,
    DeliveredUtc    datetime2(3)     NULL,
    LastError       nvarchar(500)    NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_WebhookDelivery_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_WebhookDelivery_Due ON asm.WebhookDelivery (NextAttemptUtc) WHERE DeliveredUtc IS NULL;

CREATE TABLE asm.AuditLog (
    Id              bigint IDENTITY  NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY,
    ActorType       varchar(20)      NOT NULL,   -- assessor, centre, platform, partner, system
    Actor           nvarchar(320)    NOT NULL,
    Action          varchar(80)      NOT NULL,
    TargetType      varchar(40)      NULL,
    TargetId        varchar(100)     NULL,
    Details         nvarchar(2000)   NULL,
    Ip              varchar(64)      NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_AuditLog_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_AuditLog_Created ON asm.AuditLog (CreatedUtc);

-- Only one copy of a job runs at a time across servers (zero-downtime updates run old and new side by side).
CREATE TABLE asm.JobLock (
    Name            varchar(60)      NOT NULL CONSTRAINT PK_JobLock PRIMARY KEY,
    Holder          varchar(100)     NULL,
    UntilUtc        datetime2(3)     NOT NULL
);
GO

-- ---------------------------------------------------------------------------------------------------------------
-- Row-level security on the booking tables
-- ---------------------------------------------------------------------------------------------------------------

CREATE FUNCTION sec.fn_BookingAccess (@CentreId uniqueidentifier, @AssessorId uniqueidentifier)
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN SELECT 1 AS Allowed
WHERE CAST(SESSION_CONTEXT(N'Platform') AS int) = 1
   OR @CentreId = CAST(SESSION_CONTEXT(N'CentreId') AS uniqueidentifier)
   OR @AssessorId = CAST(SESSION_CONTEXT(N'AssessorId') AS uniqueidentifier);
GO

CREATE SECURITY POLICY sec.BookingIsolation
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Booking,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Booking,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingEvidence,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingEvidence,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingDocument,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingDocument,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Quote,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Quote,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.QuoteLine,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.QuoteLine,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingResult,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingResult,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingQuery,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingQuery,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingEvent,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.BookingEvent,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Rating,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Rating,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Invoice,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Invoice,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.AccessLog,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.AccessLog
WITH (STATE = ON);
GO
