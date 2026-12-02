/*
    Messaging (build plan v3 section 11, 2 Dec 2026): centres message assessors, assessors reply once a centre has made
    contact, and both sides get alerts. Only centres start conversations: a pre-booking enquiry or a booking request
    opens one. One general thread per centre-assessor pair and one thread per booking (its booking steps are shown in
    it from asm.BookingEvent). Messages are never deleted: the sender can edit for a few minutes and every edit is kept.
    Removing, blocking, muting and reporting; alerts by email (with reply by email) and browser push; quiet hours;
    away status; average reply time. Add-only: new tables, new columns with defaults, settings, and a back-fill of
    threads for bookings made before this script.
*/

-- Centre admins choose which staff can message assessors (section 3.3, 11.3). Everyone already on a team keeps it.
ALTER TABLE asm.CentreUser ADD CanMessage bit NOT NULL CONSTRAINT DF_CentreUser_CanMessage DEFAULT 1;
-- [DECISION] 11.5 as suggested: alert emails include the message text unless the centre turns it off. Applies to
-- emails about this centre's conversations, to its staff and to the assessors.
ALTER TABLE asm.Centre ADD AlertsIncludeText bit NOT NULL CONSTRAINT DF_Centre_AlertsIncludeText DEFAULT 1;
GO

-- Away status (11.9) and average reply time (11.9) on the assessor, so search can filter and sort on them.
ALTER TABLE asm.Assessor ADD
    AwayFrom            date            NULL,
    AwayUntil           date            NULL,
    AwayMessage         nvarchar(500)   NULL,
    AwayPausesReviews   bit             NOT NULL CONSTRAINT DF_Assessor_AwayPausesReviews DEFAULT 0,
    ReplyMedianHours    decimal(9,2)    NULL,
    ReplyConversations  int             NOT NULL CONSTRAINT DF_Assessor_ReplyConversations DEFAULT 0,
    ReplyStatsUtc       datetime2(3)    NULL;
GO

CREATE TABLE asm.Conversation (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Conversation PRIMARY KEY,
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_Conversation_Centre REFERENCES asm.Centre (Id),
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_Conversation_Assessor REFERENCES asm.Assessor (Id),
    Kind            varchar(10)      NOT NULL CONSTRAINT CK_Conversation_Kind CHECK (Kind IN ('general', 'booking')),
    BookingId       uniqueidentifier NULL CONSTRAINT FK_Conversation_Booking REFERENCES asm.Booking (Id),
    OpenedByAccountId uniqueidentifier NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Conversation_Created DEFAULT SYSUTCDATETIME(),
    LastMessageUtc  datetime2(3)     NULL,
    -- When the assessor first replied (for the average reply time) and when an away auto-reply was last sent.
    FirstCentreMessageUtc datetime2(3) NULL,
    FirstReplyUtc   datetime2(3)     NULL,
    AutoReplySentUtc datetime2(3)    NULL
);
CREATE UNIQUE INDEX UX_Conversation_General ON asm.Conversation (CentreId, AssessorId) WHERE Kind = 'general';
CREATE UNIQUE INDEX UX_Conversation_Booking ON asm.Conversation (BookingId) WHERE BookingId IS NOT NULL;
CREATE INDEX IX_Conversation_Assessor ON asm.Conversation (AssessorId, LastMessageUtc);
CREATE INDEX IX_Conversation_Centre ON asm.Conversation (CentreId, LastMessageUtc);

CREATE TABLE asm.Message (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_Message PRIMARY KEY,
    -- Ever-increasing, so live updates and alerts can ask "anything after this one?".
    Seq             bigint IDENTITY  NOT NULL,
    ConversationId  uniqueidentifier NOT NULL CONSTRAINT FK_Message_Conversation REFERENCES asm.Conversation (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    SenderType      varchar(10)      NOT NULL CONSTRAINT CK_Message_SenderType CHECK (SenderType IN ('centre', 'assessor', 'system')),
    SenderAccountId uniqueidentifier NULL,
    SenderName      nvarchar(200)    NULL,
    Kind            varchar(12)      NOT NULL CONSTRAINT CK_Message_Kind CHECK (Kind IN ('message', 'enquiry', 'auto_reply')),
    Body            nvarchar(max)    NOT NULL,
    SentVia         varchar(10)      NOT NULL CONSTRAINT CK_Message_SentVia CHECK (SentVia IN ('web', 'email', 'api', 'app')),
    EnquiryBatchId  uniqueidentifier NULL,
    OffPlatformFlag bit              NOT NULL CONSTRAINT DF_Message_OffPlatform DEFAULT 0,
    LearnerDataPromptShown bit       NOT NULL CONSTRAINT DF_Message_LearnerPrompt DEFAULT 0,
    EditedUtc       datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL CONSTRAINT DF_Message_Created DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UX_Message_Seq ON asm.Message (Seq);
CREATE INDEX IX_Message_Conversation ON asm.Message (ConversationId, CreatedUtc);
CREATE INDEX IX_Message_Centre_Seq ON asm.Message (CentreId, Seq);
CREATE INDEX IX_Message_Assessor_Seq ON asm.Message (AssessorId, Seq);

CREATE TABLE asm.MessageEdit (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_MessageEdit PRIMARY KEY,
    MessageId       uniqueidentifier NOT NULL CONSTRAINT FK_MessageEdit_Message REFERENCES asm.Message (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    PreviousBody    nvarchar(max)    NOT NULL,
    EditedUtc       datetime2(3)     NOT NULL
);
CREATE INDEX IX_MessageEdit_Message ON asm.MessageEdit (MessageId);

CREATE TABLE asm.MessageAttachment (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_MessageAttachment PRIMARY KEY,
    MessageId       uniqueidentifier NOT NULL CONSTRAINT FK_MessageAttachment_Message REFERENCES asm.Message (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    FileId          uniqueidentifier NOT NULL CONSTRAINT FK_MessageAttachment_File REFERENCES asm.StoredFile (Id),
    FileName        nvarchar(200)    NOT NULL,
    ContentType     varchar(120)     NOT NULL,
    Size            int              NOT NULL,
    ScanStatus      varchar(12)      NOT NULL CONSTRAINT CK_MessageAttachment_Scan CHECK (ScanStatus IN ('clean', 'basic_check')),
    ScannedUtc      datetime2(3)     NOT NULL
);
CREATE INDEX IX_MessageAttachment_Message ON asm.MessageAttachment (MessageId);

-- Read receipts: who saw it and when ("Seen by Jo Morgan at 10:42"). Side says which side read it.
CREATE TABLE asm.MessageRead (
    MessageId       uniqueidentifier NOT NULL CONSTRAINT FK_MessageRead_Message REFERENCES asm.Message (Id),
    AccountId       uniqueidentifier NOT NULL,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    Side            varchar(10)      NOT NULL CONSTRAINT CK_MessageRead_Side CHECK (Side IN ('centre', 'assessor')),
    ReaderName      nvarchar(200)    NULL,
    ReadUtc         datetime2(3)     NOT NULL,
    CONSTRAINT PK_MessageRead PRIMARY KEY (MessageId, AccountId)
);
CREATE INDEX IX_MessageRead_Side ON asm.MessageRead (MessageId, Side);

CREATE TABLE asm.EnquiryBatch (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_EnquiryBatch PRIMARY KEY,
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_EnquiryBatch_Centre REFERENCES asm.Centre (Id),
    SentByAccountId uniqueidentifier NULL,
    AssessorCount   int              NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL
);

-- Removing (by the centre) and blocking (by the assessor). 'pending' waits for open bookings to close.
CREATE TABLE asm.ConversationBlock (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_ConversationBlock PRIMARY KEY,
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_ConversationBlock_Centre REFERENCES asm.Centre (Id),
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_ConversationBlock_Assessor REFERENCES asm.Assessor (Id),
    BlockedBy       varchar(10)      NOT NULL CONSTRAINT CK_ConversationBlock_By CHECK (BlockedBy IN ('centre', 'assessor')),
    AccountId       uniqueidentifier NULL,
    ByName          nvarchar(200)    NULL,
    Status          varchar(10)      NOT NULL CONSTRAINT CK_ConversationBlock_Status CHECK (Status IN ('pending', 'active', 'lifted')),
    CreatedUtc      datetime2(3)     NOT NULL,
    ActiveUtc       datetime2(3)     NULL,
    LiftedUtc       datetime2(3)     NULL
);
CREATE INDEX IX_ConversationBlock_Pair ON asm.ConversationBlock (CentreId, AssessorId, Status);

CREATE TABLE asm.ConversationMute (
    ConversationId  uniqueidentifier NOT NULL CONSTRAINT FK_ConversationMute_Conversation REFERENCES asm.Conversation (Id),
    AccountId       uniqueidentifier NOT NULL,
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    CreatedUtc      datetime2(3)     NOT NULL,
    CONSTRAINT PK_ConversationMute PRIMARY KEY (ConversationId, AccountId)
);

-- Reports of abusive, threatening or illegal messages, for Ecordia's moderation queue (Platform › Message reports).
CREATE TABLE asm.MessageReport (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_MessageReport PRIMARY KEY,
    MessageId       uniqueidentifier NOT NULL CONSTRAINT FK_MessageReport_Message REFERENCES asm.Message (Id),
    CentreId        uniqueidentifier NOT NULL,
    AssessorId      uniqueidentifier NOT NULL,
    ReportedByAccountId uniqueidentifier NULL,
    ReportedBySide  varchar(10)      NOT NULL,
    ReportedByName  nvarchar(200)    NULL,
    Reason          varchar(20)      NOT NULL CONSTRAINT CK_MessageReport_Reason CHECK (Reason IN ('abusive', 'threatening', 'illegal')),
    Detail          nvarchar(2000)   NULL,
    Status          varchar(10)      NOT NULL CONSTRAINT CK_MessageReport_Status CHECK (Status IN ('open', 'closed')),
    Outcome         varchar(20)      NULL CONSTRAINT CK_MessageReport_Outcome CHECK (Outcome IN ('no_action', 'warned', 'suspended')),
    OutcomeNote     nvarchar(1000)   NULL,
    HandledBy       nvarchar(200)    NULL,
    HandledUtc      datetime2(3)     NULL,
    CreatedUtc      datetime2(3)     NOT NULL
);
CREATE INDEX IX_MessageReport_Status ON asm.MessageReport (Status, CreatedUtc);

-- What each person wants: per channel (email, push) instant, hourly, daily or off; quiet hours (UK time).
CREATE TABLE asm.NotificationPreference (
    AccountId       uniqueidentifier NOT NULL CONSTRAINT FK_NotificationPreference_Account REFERENCES asm.Account (Id),
    Channel         varchar(10)      NOT NULL CONSTRAINT CK_NotificationPreference_Channel CHECK (Channel IN ('email', 'push')),
    Frequency       varchar(10)      NOT NULL CONSTRAINT CK_NotificationPreference_Frequency CHECK (Frequency IN ('instant', 'hourly', 'daily', 'off')),
    QuietFrom       time(0)          NULL,
    QuietUntil      time(0)          NULL,
    LastDigestUtc   datetime2(3)     NULL,
    CONSTRAINT PK_NotificationPreference PRIMARY KEY (AccountId, Channel)
);

-- Which messages each person has been alerted about, per conversation and channel (one email per conversation per gap).
CREATE TABLE asm.MessageAlert (
    ConversationId  uniqueidentifier NOT NULL CONSTRAINT FK_MessageAlert_Conversation REFERENCES asm.Conversation (Id),
    AccountId       uniqueidentifier NOT NULL,
    Channel         varchar(10)      NOT NULL,
    CoveredSeq      bigint           NOT NULL,
    LastSentUtc     datetime2(3)     NOT NULL,
    -- Email only: the reply-to address carries this, so a reply by email lands in the right conversation as the right person.
    ReplyToken      varchar(24)      NULL,
    CONSTRAINT PK_MessageAlert PRIMARY KEY (ConversationId, AccountId, Channel)
);

CREATE UNIQUE INDEX UX_MessageAlert_ReplyToken ON asm.MessageAlert (ReplyToken) WHERE ReplyToken IS NOT NULL;

-- Browser push subscriptions (the marketplace website). Ecordiapp push comes through the e-portfolio's webhooks.
CREATE TABLE asm.PushSubscription (
    Id              uniqueidentifier NOT NULL CONSTRAINT PK_PushSubscription PRIMARY KEY,
    AccountId       uniqueidentifier NOT NULL CONSTRAINT FK_PushSubscription_Account REFERENCES asm.Account (Id),
    Endpoint        nvarchar(800)    NOT NULL,
    P256dh          varchar(200)     NOT NULL,
    Auth            varchar(100)     NOT NULL,
    UserAgent       nvarchar(300)    NULL,
    CreatedUtc      datetime2(3)     NOT NULL,
    LastErrorUtc    datetime2(3)     NULL,
    RemovedUtc      datetime2(3)     NULL
);
CREATE INDEX IX_PushSubscription_Account ON asm.PushSubscription (AccountId) WHERE RemovedUtc IS NULL;
GO

-- Both sides see their own conversations and everything in them (the booking tables' rule).
ALTER SECURITY POLICY sec.BookingIsolation
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Conversation,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Conversation,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Message,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.Message,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageEdit,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageEdit,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageAttachment,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageAttachment,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageRead,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageRead,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.ConversationBlock,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.ConversationBlock,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.ConversationMute,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.ConversationMute,
    ADD FILTER PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageReport,
    ADD BLOCK PREDICATE sec.fn_BookingAccess(CentreId, AssessorId) ON asm.MessageReport;
GO
ALTER SECURITY POLICY sec.CentreIsolation
    ADD FILTER PREDICATE sec.fn_CentreAccess(CentreId) ON asm.EnquiryBatch,
    ADD BLOCK PREDICATE sec.fn_CentreAccess(CentreId) ON asm.EnquiryBatch;
GO

-- Threads for bookings made before messaging: each booking gets its thread, each pair its general thread.
INSERT asm.Conversation (Id, CentreId, AssessorId, Kind, BookingId, OpenedByAccountId, CreatedUtc, LastMessageUtc)
SELECT NEWID(), b.CentreId, b.AssessorId, 'booking', b.Id, b.RequestedBy, b.CreatedUtc, b.CreatedUtc
FROM asm.Booking b WHERE NOT EXISTS (SELECT 1 FROM asm.Conversation c WHERE c.BookingId = b.Id);
INSERT asm.Conversation (Id, CentreId, AssessorId, Kind, BookingId, OpenedByAccountId, CreatedUtc, LastMessageUtc)
SELECT NEWID(), p.CentreId, p.AssessorId, 'general', NULL, NULL, p.FirstUtc, p.FirstUtc
FROM (SELECT CentreId, AssessorId, MIN(CreatedUtc) AS FirstUtc FROM asm.Booking GROUP BY CentreId, AssessorId) p
WHERE NOT EXISTS (SELECT 1 FROM asm.Conversation c WHERE c.CentreId = p.CentreId AND c.AssessorId = p.AssessorId AND c.Kind = 'general');
GO

-- Starting figures (the spec's square-bracket values), changed on Platform › Prices and fees › Messaging.
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.enquiry_max')          INSERT asm.Setting ([Key], Value) VALUES ('messaging.enquiry_max', N'10');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.attachment_mb')        INSERT asm.Setting ([Key], Value) VALUES ('messaging.attachment_mb', N'10');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.edit_minutes')         INSERT asm.Setting ([Key], Value) VALUES ('messaging.edit_minutes', N'5');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.email_after_minutes')  INSERT asm.Setting ([Key], Value) VALUES ('messaging.email_after_minutes', N'5');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.email_gap_minutes')    INSERT asm.Setting ([Key], Value) VALUES ('messaging.email_gap_minutes', N'15');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.retention_years')      INSERT asm.Setting ([Key], Value) VALUES ('messaging.retention_years', N'6');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.reply_days')           INSERT asm.Setting ([Key], Value) VALUES ('messaging.reply_days', N'90');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'messaging.reply_min')            INSERT asm.Setting ([Key], Value) VALUES ('messaging.reply_min', N'5');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'marketplace.non_circumvention_months') INSERT asm.Setting ([Key], Value) VALUES ('marketplace.non_circumvention_months', N'12');
GO
