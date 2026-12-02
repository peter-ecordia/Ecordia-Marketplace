/*
    Starting prices and settings. Add-only: a row is added only when it isn't there, so a system admin's later change
    on Platform › Prices and fees is never overwritten.

    Assessor subscription prices haven't been agreed yet (spec section 12), so they start with no amount: assessors can
    sign up but can't pay until a system admin sets a price. The booking fee and time limits use the spec's suggested
    starting points (10% or £5, whichever is higher; 48 hours to respond; 3 working days to query; 5 working days to
    make a fix).
*/

IF NOT EXISTS (SELECT 1 FROM asm.Price WHERE Item = 'listing-month')
    INSERT asm.Price (Item, Name, Interval, AmountPence) VALUES ('listing-month', N'Assessor listing, monthly', 'month', NULL);
IF NOT EXISTS (SELECT 1 FROM asm.Price WHERE Item = 'listing-year')
    INSERT asm.Price (Item, Name, Interval, AmountPence) VALUES ('listing-year', N'Assessor listing, yearly', 'year', NULL);

IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'fee.percent')         INSERT asm.Setting ([Key], Value) VALUES ('fee.percent', N'10');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'fee.minimum_pence')   INSERT asm.Setting ([Key], Value) VALUES ('fee.minimum_pence', N'500');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'time.respond_hours')  INSERT asm.Setting ([Key], Value) VALUES ('time.respond_hours', N'48');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'time.review_working_days') INSERT asm.Setting ([Key], Value) VALUES ('time.review_working_days', N'3');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'time.fix_working_days')    INSERT asm.Setting ([Key], Value) VALUES ('time.fix_working_days', N'5');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'time.access_days_after')   INSERT asm.Setting ([Key], Value) VALUES ('time.access_days_after', N'0');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'renewal.reminder_days_year')  INSERT asm.Setting ([Key], Value) VALUES ('renewal.reminder_days_year', N'30');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'renewal.reminder_days_month') INSERT asm.Setting ([Key], Value) VALUES ('renewal.reminder_days_month', N'3');
IF NOT EXISTS (SELECT 1 FROM asm.Setting WHERE [Key] = 'compliance.reminder_days')   INSERT asm.Setting ([Key], Value) VALUES ('compliance.reminder_days', N'30');
