/*
    Favourite assessors (Peter, 2 Dec 2026: "Centres need to be able to flag assessors as favourite so they can
    easily find them"). A favourite belongs to the centre, so everyone in the centre's team sees the same list; who
    added each one is kept. Only that centre (and Ecordia's platform team) can see its favourites: the assessor
    can't see who has favourited them. Add-only.
*/

CREATE TABLE asm.CentreFavourite (
    CentreId        uniqueidentifier NOT NULL CONSTRAINT FK_CentreFavourite_Centre REFERENCES asm.Centre (Id) ON DELETE CASCADE,
    AssessorId      uniqueidentifier NOT NULL CONSTRAINT FK_CentreFavourite_Assessor REFERENCES asm.Assessor (Id) ON DELETE CASCADE,
    AddedByAccountId uniqueidentifier NULL,
    AddedUtc        datetime2(3)     NOT NULL CONSTRAINT DF_CentreFavourite_Added DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_CentreFavourite PRIMARY KEY (CentreId, AssessorId)
);
GO

-- The centre's own rows only (the booking tables' rule without the assessor side).
CREATE FUNCTION sec.fn_CentreAccess (@CentreId uniqueidentifier)
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN SELECT 1 AS Allowed
WHERE CAST(SESSION_CONTEXT(N'Platform') AS int) = 1
   OR @CentreId = CAST(SESSION_CONTEXT(N'CentreId') AS uniqueidentifier);
GO

CREATE SECURITY POLICY sec.CentreIsolation
    ADD FILTER PREDICATE sec.fn_CentreAccess(CentreId) ON asm.CentreFavourite,
    ADD BLOCK PREDICATE sec.fn_CentreAccess(CentreId) ON asm.CentreFavourite
    WITH (STATE = ON);
GO
