<#
 PC Store CRM - Phase 9 + 10 migration preservation check (disposable databases only).

 Builds uniquely named copies on SQL Server LocalDB along the real upgrade path:
   tenant: Phase 7 schema -> DEMO seed -> Phase 8B/8C/8D -> checksum A -> Phase 9 -> checksum B -> Down -> checksum C -> Up
   master: Phase 8A schema -> sample company/user rows -> checksum A -> Phase 9 -> checksum B -> Down -> Up
 Passes only if every original table's row count and checksum, and every Phase 8 table's row count,
 are identical before and after Phase 9 (and after rolling it back). The copies are dropped at the end.
 It never connects to PCStoreCRM_Master / PCStoreCRM_Tenant1.

 Usage (from the repository root, after building the solution):
   powershell -ExecutionPolicy Bypass -File tests\Phase9_MigrationPreservation.ps1 -DataDir C:\Users\<you>\IT13_TestData
#>
param([Parameter(Mandatory = $true)][string]$DataDir)
$ErrorActionPreference = 'Stop'
$server = '(localdb)\MSSQLLocalDB'
$suffix = [guid]::NewGuid().ToString('N').Substring(0, 12)
$tenant = "PcStoreMig_${suffix}_Tenant"
$master = "PcStoreMig_${suffix}_Master"
$files = Join-Path (Resolve-Path $DataDir) "PcStoreMig_$suffix"
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $env:TEMP "PcStoreMig_$suffix"
New-Item -ItemType Directory -Force $files, $work | Out-Null
$created = @()

function Sql([string]$db, [string]$query) {
    $out = sqlcmd -S $server -E -I -b -W -h -1 -d $db -Q "SET NOCOUNT ON; $query"
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed on ${db}: $out" }
    return $out
}
function SqlFile([string]$path) {
    $out = sqlcmd -S $server -E -I -b -W -i $path
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed for ${path}: $out" }
    return $out
}
function Ef([string]$context, [string]$db, [string]$target) {
    $cs = "Server=$server;Database=$db;Trusted_Connection=True;TrustServerCertificate=True;"
    Push-Location (Join-Path $root 'Printcconnect.api')
    # Windows PowerShell 5.1 turns informational stderr lines (EF's migration-lock notice) into errors under 'Stop';
    # success is judged by the exit code instead.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = dotnet ef database update $target --project ..\PrintConnect.infrastructure --startup-project ..\PrintConnect.infrastructure `
            --context $context --connection $cs --no-build 2>&1 | ForEach-Object { "$_" }
        if ($LASTEXITCODE -ne 0) { throw "EF update to $target failed: $($out | Select-Object -Last 5)" }
    } finally { $ErrorActionPreference = $previous; Pop-Location }
}
# Same column lists as DB_SCRIPTS\Phase8_Preservation_Checksum.sql, pointed at the disposable copies,
# plus row counts of the Phase 8 tables (which Phase 9 must not touch either).
function Checksum() {
    $text = [IO.File]::ReadAllText((Join-Path $root 'DB_SCRIPTS\Phase8_Preservation_Checksum.sql'), [Text.Encoding]::UTF8)
    $text = $text.Replace('[PCStoreCRM_Tenant1]', "[$tenant]").Replace('[PCStoreCRM_Master]', "[$master]")
    $path = Join-Path $work 'checksum.sql'
    [IO.File]::WriteAllText($path, $text, [Text.Encoding]::UTF8)
    $original = SqlFile $path | Where-Object { $_ -match '\S' -and $_ -notmatch '^-+' -and $_ -notmatch '^Db\s' }
    $union = (@('Branches','BranchInventories','StockMovements','StockTransfers','StockTransferItems',
        'SalesReturns','SalesReturnItems','ReturnInspections','ReturnDispositions','OrderItemReturnBalances','OrderStatusHistory') |
        ForEach-Object { "SELECT '$_' t, (SELECT COUNT(*) FROM dbo.[$_]) c" }) -join ' UNION ALL '
    $phase8 = Sql $tenant "SELECT CONCAT(t, '=', c) FROM ($union) x ORDER BY t"
    $phase8Master = Sql $master "SELECT CONCAT('CompanyUsers=', COUNT(*)) FROM dbo.CompanyUsers UNION ALL SELECT CONCAT('PlatformAuditLogs=', COUNT(*)) FROM dbo.PlatformAuditLogs"
    return (@($original) + @($phase8) + @($phase8Master)) -join "`n"
}
function Require([string]$name, [bool]$ok) {
    if (-not $ok) { throw "FAIL $name" }
    Write-Output "PASS $name"
}

try {
    foreach ($db in $tenant, $master) {
        $f = Join-Path $files $db
        Sql 'master' "CREATE DATABASE [$db] ON PRIMARY (NAME=N'$db', FILENAME=N'$f.mdf') LOG ON (NAME=N'${db}_log', FILENAME=N'${f}_log.ldf')" | Out-Null
        $created += $db
    }
    Write-Output "Disposable copies: $tenant, $master"

    # Tenant: Phase 7 schema, then the classroom DEMO seed, then the Phase 8 upgrade (as on the real database).
    Ef 'TenantCrmDbContext' $tenant '20261122110000_SeparateComplaints'
    $seed = [IO.File]::ReadAllText((Join-Path $root 'DEMO_DATA\01_Seed_PCStoreCRM_Tenant1.sql'), [Text.Encoding]::UTF8).Replace('[PCStoreCRM_Tenant1]', "[$tenant]")
    [IO.File]::WriteAllText((Join-Path $work 'seed.sql'), $seed, [Text.Encoding]::UTF8)
    SqlFile (Join-Path $work 'seed.sql') | Out-Null
    Ef 'TenantCrmDbContext' $tenant '20261127104238_Phase8D_ReturnsAndRejections'

    # Master: Phase 8A schema plus one company, its database mapping, one user and a membership.
    Ef 'MasterCrmDbContext' $master '20261127054254_Phase8A_TenantMembershipAndAudit'
    Sql $master @"
INSERT dbo.Companies (CompanyCode, CompanyName, IsActive, CreatedAt) VALUES ('MIG1', 'Migration Test Store', 1, SYSUTCDATETIME());
INSERT dbo.CompanyDatabases (CompanyId, ServerName, DatabaseName, CredentialKey, IsActive) VALUES (SCOPE_IDENTITY(), '$server', '$tenant', '', 1);
INSERT dbo.AspNetUsers (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, SecurityStamp, ConcurrencyStamp, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount)
VALUES (CONVERT(nvarchar(36), NEWID()), 'mig@example.invalid', 'MIG@EXAMPLE.INVALID', 'mig@example.invalid', 'MIG@EXAMPLE.INVALID', 1, CONVERT(nvarchar(36), NEWID()), CONVERT(nvarchar(36), NEWID()), 0, 0, 1, 0);
INSERT dbo.CompanyUsers (UserId, CompanyId, DisplayName) SELECT Id, (SELECT MAX(CompanyId) FROM dbo.Companies), 'Migration Admin' FROM dbo.AspNetUsers;
"@ | Out-Null

    $before = Checksum
    $demoOrders = Sql $tenant "SELECT COUNT(*) FROM dbo.Orders"
    Require "Demo data present before Phase 9 (orders: $($demoOrders.Trim()))" ([int]$demoOrders.Trim() -gt 0)

    Ef 'TenantCrmDbContext' $tenant '20261130053153_Phase10_ComplaintReviewAndRatings'   # Phase 9 + Phase 10
    Ef 'MasterCrmDbContext' $master '20261129061251_Phase9_SubscriptionsAndTerms'
    $after = Checksum
    Require 'Phase 9 + 10 Up leaves every existing table (rows + checksums) unchanged' ($before -ceq $after)
    $newTenant = Sql $tenant "SELECT COUNT(*) FROM sys.tables WHERE name IN ('CustomerAssignments','Leads','FollowUps','Promotions','BusinessSettings')"
    $newMaster = Sql $master "SELECT COUNT(*) FROM sys.tables WHERE name IN ('SubscriptionPlans','CompanySubscriptions','TermsVersions','CompanyTermsAcceptances')"
    Require 'Phase 9 Up creates the 5 tenant and 4 master tables' (($newTenant.Trim() -eq '5') -and ($newMaster.Trim() -eq '4'))
    $unrated = Sql $tenant "SELECT CONCAT((SELECT COUNT(*) FROM dbo.Inquiries), '/', (SELECT COUNT(*) FROM dbo.Inquiries WHERE Rating IS NULL), '/', (SELECT COUNT(*) FROM dbo.Complaints WHERE UpdatedAt IS NOT NULL))"
    $parts = $unrated.Trim().Split('/')
    Require "Phase 10 Up: all $($parts[0]) existing inquiries stay unrated and no complaint is marked edited" (($parts[0] -eq $parts[1]) -and ($parts[2] -eq '0'))

    Ef 'TenantCrmDbContext' $tenant '20261127104238_Phase8D_ReturnsAndRejections'
    Ef 'MasterCrmDbContext' $master '20261127054254_Phase8A_TenantMembershipAndAudit'
    $rolledBack = Checksum
    Require 'Phase 10 + 9 Down removes only the new tables; existing data unchanged' ($before -ceq $rolledBack)
    $leftTenant = Sql $tenant "SELECT COUNT(*) FROM sys.tables WHERE name IN ('CustomerAssignments','Leads','FollowUps','Promotions','BusinessSettings')"
    $leftMaster = Sql $master "SELECT COUNT(*) FROM sys.tables WHERE name IN ('SubscriptionPlans','CompanySubscriptions','TermsVersions','CompanyTermsAcceptances')"
    Require 'Phase 9 Down drops all Phase 9 tables' (($leftTenant.Trim() -eq '0') -and ($leftMaster.Trim() -eq '0'))

    Ef 'TenantCrmDbContext' $tenant '20261130053153_Phase10_ComplaintReviewAndRatings'
    Ef 'MasterCrmDbContext' $master '20261129061251_Phase9_SubscriptionsAndTerms'
    Require 'Phase 9 + 10 re-apply cleanly after rollback' ((Checksum) -ceq $before)
    Write-Output 'Phase 9 migration preservation: all checks passed.'
}
finally {
    foreach ($db in $created) { sqlcmd -S $server -E -I -Q "ALTER DATABASE [$db] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$db];" | Out-Null }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
    if ((Test-Path $files) -and -not (Get-ChildItem $files)) { Remove-Item $files }
}
