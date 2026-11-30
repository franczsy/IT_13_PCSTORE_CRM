BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    DROP TABLE [CompanySubscriptions];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    DROP TABLE [CompanyTermsAcceptances];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    DROP TABLE [SubscriptionPlans];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    DROP TABLE [TermsVersions];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms';
END;

COMMIT;
GO

