/*
    Launch incentives (Peter's "Assessor Marketplace – Launch Incentives", version 1, 2 December 2026):
      2. a free period for new assessors (Stripe trial), one per assessor;
      3. referral rewards (free months added to the referrer's subscription), capped per subscription term;
      4. free bookings for centres (no booking fee on their first jobs, within a time limit);
      5. nightly routines keeping the standards and learning aims lists up to date.
    Every value is a setting (asm.Setting), changed on Platform › Launch incentives and logged with the old and new
    values. Changes apply to new sign-ups and referrals; anyone already in a free period or owed a reward keeps the
    terms that applied when they qualified, so those terms are copied onto their rows. Add-only.
*/

ALTER TABLE asm.Assessor ADD
    Mobile              nvarchar(30)  NULL,
    ReferralCode        varchar(12)   NULL,
    -- The free period they got (months, copied from the setting when they paid) and when it ends.
    FreePeriodMonths    int           NULL,
    TrialEndsUtc        datetime2(3)  NULL,
    TrialReminderSentUtc datetime2(3) NULL,
    CardFingerprint     varchar(64)   NULL,
    -- When the current subscription term began (the cap on referral rewards resets then) and the first real payment.
    TermStartUtc        datetime2(3)  NULL,
    FirstPaidUtc        datetime2(3)  NULL;
GO
CREATE UNIQUE INDEX UQ_Assessor_ReferralCode ON asm.Assessor (ReferralCode) WHERE ReferralCode IS NOT NULL;
CREATE INDEX IX_Assessor_Mobile ON asm.Assessor (Mobile) WHERE Mobile IS NOT NULL;
CREATE INDEX IX_Assessor_Fingerprint ON asm.Assessor (CardFingerprint) WHERE CardFingerprint IS NOT NULL;

-- Every free period given: one per assessor, matched on email, mobile and card fingerprint.
CREATE TABLE asm.FreePeriodClaim (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_FreePeriodClaim PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_FreePeriodClaim_Assessor REFERENCES asm.Assessor (Id),
    Email           nvarchar(320)    NOT NULL,
    Mobile          nvarchar(30)     NULL,
    CardFingerprint varchar(64)      NULL,
    Months          int              NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_FreePeriodClaim_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_FreePeriodClaim_Email ON asm.FreePeriodClaim (Email);
CREATE INDEX IX_FreePeriodClaim_Mobile ON asm.FreePeriodClaim (Mobile) WHERE Mobile IS NOT NULL;
CREATE INDEX IX_FreePeriodClaim_Card ON asm.FreePeriodClaim (CardFingerprint) WHERE CardFingerprint IS NOT NULL;

-- One row per referred assessor. Status: signed_up -> in_free_period -> rewarded (or capped / held / withdrawn /
-- self_referral). RewardMonths and the dates are copied when the reward is earned.
CREATE TABLE asm.Referral (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Referral PRIMARY KEY,
    ReferrerId      uniqueidentifier NOT NULL CONSTRAINT FK_Referral_Referrer REFERENCES asm.Assessor (Id),
    ReferredId      uniqueidentifier NOT NULL CONSTRAINT FK_Referral_Referred REFERENCES asm.Assessor (Id),
    Code            varchar(12)      NOT NULL,
    Status          varchar(20)      NOT NULL CONSTRAINT CK_Referral_Status CHECK (Status IN
                        ('signed_up', 'in_free_period', 'rewarded', 'capped', 'held', 'withdrawn', 'self_referral')),
    Manual          bit              NOT NULL CONSTRAINT DF_Referral_Manual DEFAULT 0,
    AddedBy         nvarchar(320)    NULL,
    RewardMonths    int              NULL,
    EarnedUtc       datetime2(3)     NULL,
    RewardAppliedUtc datetime2(3)    NULL,
    -- The free months: they start when the referrer's paid time would have ended, and run to RewardToUtc.
    RewardFromUtc   datetime2(3)     NULL,
    RewardToUtc     datetime2(3)     NULL,
    FirstInvoiceId  varchar(100)     NULL,
    Note            nvarchar(500)    NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Referral_Created DEFAULT SYSUTCDATETIME(),
    UpdatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Referral_Updated DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UQ_Referral_Referred ON asm.Referral (ReferredId);
CREATE INDEX IX_Referral_Referrer ON asm.Referral (ReferrerId, Status);

-- Free bookings for centres: copied on the centre's first quote from the settings then, so later changes don't
-- take away what it was offered.
ALTER TABLE asm.Centre ADD
    FreeBookings        int          NULL,
    FreeBookingsUntil   datetime2(3) NULL;
GO
ALTER TABLE asm.Quote ADD FeeWaived bit NOT NULL CONSTRAINT DF_Quote_FeeWaived DEFAULT 0;
GO

-- The registers, kept up to date every night. Nothing is ever removed: a code missing from a feed is counted as
-- withdrawn (Retired = 1) but stays selectable, so profiles and bookings are never affected.
ALTER TABLE asm.Register ADD
    Version             varchar(10)   NULL,
    Status              nvarchar(60)  NULL,
    AwardingBody        nvarchar(200) NULL,
    SectorSubjectArea   nvarchar(200) NULL,
    QualificationNumber varchar(20)   NULL,
    OperationalStartDate date         NULL,
    RegulationStartDate date          NULL,
    UpdatedUtc          datetime2(3)  NULL;
GO

CREATE TABLE asm.RegisterSync (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_RegisterSync PRIMARY KEY,
    Kind            varchar(10)      NOT NULL,   -- standard, aim
    StartedUtc      datetime2(3)     NOT NULL,
    FinishedUtc     datetime2(3)     NULL,
    Status          varchar(10)      NOT NULL CONSTRAINT CK_RegisterSync_Status CHECK (Status IN ('running', 'ok', 'failed')),
    Added           int              NOT NULL CONSTRAINT DF_RegisterSync_Added DEFAULT 0,
    Changed         int              NOT NULL CONSTRAINT DF_RegisterSync_Changed DEFAULT 0,
    Withdrawn       int              NOT NULL CONSTRAINT DF_RegisterSync_Withdrawn DEFAULT 0,
    Error           nvarchar(1000)   NULL,
    RunBy           nvarchar(320)    NOT NULL
);
CREATE INDEX IX_RegisterSync_Kind ON asm.RegisterSync (Kind, StartedUtc);

-- Qualifications an assessor types in because they aren't in LARS: shown as "not on the national register".
CREATE TABLE asm.CustomSkill (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_CustomSkill PRIMARY KEY,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_CustomSkill_Assessor REFERENCES asm.Assessor (Id) ON DELETE CASCADE,
    Title           nvarchar(300)    NOT NULL,
    AwardingBody    nvarchar(200)    NULL,
    Level           varchar(10)      NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_CustomSkill_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_CustomSkill_Assessor ON asm.CustomSkill (AssessorId);
GO

-- Starting values. [X] in the spec isn't decided yet; these are placeholders Ecordia changes on the platform page.
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'incentive.free_period_months')    INSERT asm.Setting ([Key], Value) VALUES ('incentive.free_period_months', N'3');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'incentive.free_period_reminder_days') INSERT asm.Setting ([Key], Value) VALUES ('incentive.free_period_reminder_days', N'7');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'referral.reward_months_month')   INSERT asm.Setting ([Key], Value) VALUES ('referral.reward_months_month', N'2');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'referral.reward_months_year')    INSERT asm.Setting ([Key], Value) VALUES ('referral.reward_months_year', N'2');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'referral.cap')                   INSERT asm.Setting ([Key], Value) VALUES ('referral.cap', N'3');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'centre.free_bookings')           INSERT asm.Setting ([Key], Value) VALUES ('centre.free_bookings', N'3');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'centre.free_bookings_days')      INSERT asm.Setting ([Key], Value) VALUES ('centre.free_bookings_days', N'90');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'marketplace.launch_date')        INSERT asm.Setting ([Key], Value) VALUES ('marketplace.launch_date', N'');
GO
-- The free period a checkout was started with.
ALTER TABLE asm.PendingCheckout ADD FreeMonths int NULL;
