PC Store CRM Phase 5 reviewed fix

1. Open PrintConnectCRM.slnx in Visual Studio.
2. Set Printcconnect.api startup project and select http profile (port 5214).
3. Start API, then start WinForms separately.
4. Login and verify /auth/check. If 401 remains, inspect API authentication debug logs.
5. Do not delete your databases. CompanyId=1 requires an active CompanyDatabases record and tenant schema.

Changes: enforce Identity.Bearer on protected endpoints; retain existing Identity API registration; enable auth debug logging in Development; clarify WinForms error.
This is not a verified runtime fix: Windows LocalDB and .NET runtime are not available in this environment.
