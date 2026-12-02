/*
    Disputes and IQA peer review (spec 11, 2 Dec 2026): "Any dispute still open goes to peer review by an independent,
    verified IQA picked at random from the marketplace, paid a small fixed fee by the losing side, whose decision is
    final. The hold stays in place until it's resolved."

    After the automatic rule (fix made in time: paid in full; not made: refunded) the booking waits as
    'outcome_pending' for the dispute window. The losing side can send it to peer review ('disputed'); otherwise the
    automatic outcome is applied when the window closes. Add-only: new tables, new columns, and the booking status
    check widened to allow the two new statuses.
*/

ALTER TABLE asm.Booking DROP CONSTRAINT CK_Booking_Status;
ALTER TABLE asm.Booking ADD CONSTRAINT CK_Booking_Status CHECK (Status IN (
    'requested', 'quoted', 'declined', 'lapsed', 'withdrawn', 'approved', 'in_progress',
    'change_requested', 'submitted', 'fix_requested', 'completed', 'refunded', 'cancelled',
    'cancel_claim', 'outcome_pending', 'disputed'));
GO

-- The automatic outcome waiting for the dispute window: 'pay' (assessor paid in full) or 'refund' (centre refunded).
ALTER TABLE asm.Booking ADD
    PendingOutcome      varchar(10)  NULL,
    DisputeWindowEndsUtc datetime2(3) NULL;
GO

-- Assessors who are IQAs opt in to reviewing disputes.
ALTER TABLE asm.Assessor ADD ReviewsDisputes bit NOT NULL CONSTRAINT DF_Assessor_ReviewsDisputes DEFAULT 0;
GO

CREATE TABLE asm.Dispute (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Dispute PRIMARY KEY,
    BookingId       uniqueidentifier NOT NULL CONSTRAINT FK_Dispute_Booking REFERENCES asm.Booking (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    RaisedBy        varchar(10)      NOT NULL CONSTRAINT CK_Dispute_RaisedBy CHECK (RaisedBy IN ('centre', 'assessor')),
    RaisedByAccount uniqueidentifier NULL,
    -- What the automatic rule decided, which the raising side disputes.
    AutomaticOutcome varchar(10)     NOT NULL CONSTRAINT CK_Dispute_Auto CHECK (AutomaticOutcome IN ('pay', 'refund')),
    Status          varchar(20)      NOT NULL CONSTRAINT CK_Dispute_Status CHECK (Status IN ('finding_reviewer', 'with_reviewer', 'no_reviewer', 'decided')),
    ReviewerId      uniqueidentifier NULL CONSTRAINT FK_Dispute_Reviewer REFERENCES asm.Assessor (Id),
    -- The fee before VAT, and the VAT rate of the reviewer (0 when not VAT-registered), fixed when they accept.
    FeePence        int              NOT NULL,
    FeeVatRate      decimal(5,4)     NULL,
    -- 'assessor': the assessor is upheld and paid in full. 'centre': the centre is upheld and refunded.
    Decision        varchar(10)      NULL CONSTRAINT CK_Dispute_Decision CHECK (Decision IN ('assessor', 'centre')),
    DecisionReasons nvarchar(4000)   NULL,
    DecidedUtc      datetime2(3)     NULL,
    FeePaidBy       varchar(10)      NULL,
    FeeStatus       varchar(10)      NULL CONSTRAINT CK_Dispute_FeeStatus CHECK (FeeStatus IN ('charged', 'owed')),
    FeeTotalPence   int              NULL,
    FeePaymentIntentId varchar(100)  NULL,
    FeeProblem      nvarchar(500)    NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Dispute_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_Dispute_Booking ON asm.Dispute (BookingId);
CREATE INDEX IX_Dispute_Reviewer ON asm.Dispute (ReviewerId) WHERE ReviewerId IS NOT NULL;

-- What each side wants the reviewer to know.
CREATE TABLE asm.DisputeStatement (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_DisputeStatement PRIMARY KEY,
    DisputeId       uniqueidentifier NOT NULL CONSTRAINT FK_DisputeStatement_Dispute REFERENCES asm.Dispute (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    [From]          varchar(10)      NOT NULL CONSTRAINT CK_DisputeStatement_From CHECK ([From] IN ('centre', 'assessor')),
    AccountId       uniqueidentifier NULL,
    Text            nvarchar(4000)   NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_DisputeStatement_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_DisputeStatement_Dispute ON asm.DisputeStatement (DisputeId);

-- Each IQA asked, in turn: they accept or decline in time, then decide in time, or the next is picked at random.
CREATE TABLE asm.DisputeInvite (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_DisputeInvite PRIMARY KEY,
    DisputeId       uniqueidentifier NOT NULL CONSTRAINT FK_DisputeInvite_Dispute REFERENCES asm.Dispute (Id),
    ReviewerId      uniqueidentifier NOT NULL CONSTRAINT FK_DisputeInvite_Reviewer REFERENCES asm.Assessor (Id),
    Status          varchar(10)      NOT NULL CONSTRAINT CK_DisputeInvite_Status CHECK (Status IN ('invited', 'accepted', 'declined', 'lapsed', 'decided')),
    DeclineReason   nvarchar(500)    NULL,
    RespondByUtc    datetime2(3)     NOT NULL,
    DecideByUtc     datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_DisputeInvite_Created DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_DisputeInvite_Reviewer ON asm.DisputeInvite (ReviewerId, Status);
CREATE INDEX IX_DisputeInvite_Dispute ON asm.DisputeInvite (DisputeId);
GO

-- The two sides see their own disputes (RLS, as the booking tables); reviewers reach theirs through the service,
-- which checks they're the invited or accepted IQA.
ALTER SECURITY POLICY sec.BookingIsolation
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Dispute,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Dispute,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.DisputeStatement,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.DisputeStatement;
GO

-- Starting figures, changed on Platform › Prices and fees.
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'dispute.fee_pence')               INSERT asm.Setting ([Key], Value) VALUES ('dispute.fee_pence', N'2500');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'time.dispute_window_working_days') INSERT asm.Setting ([Key], Value) VALUES ('time.dispute_window_working_days', N'3');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'time.reviewer_accept_hours')       INSERT asm.Setting ([Key], Value) VALUES ('time.reviewer_accept_hours', N'48');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'time.reviewer_decide_working_days') INSERT asm.Setting ([Key], Value) VALUES ('time.reviewer_decide_working_days', N'5');
