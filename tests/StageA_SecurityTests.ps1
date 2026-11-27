<#
 PC STORE CRM - PHASE 8 STAGE A SECURITY TESTS (ISOLATED TEST DATABASES ONLY)

 What it does:
   1. Restores the given backups as PCStoreCRM_Master_StageATest / PCStoreCRM_Tenant1_StageATest
      (drops and recreates ONLY those *_StageATest copies). Real databases are never touched.
   2. Points the TEST master's Company 1 at the TEST tenant copy and adds a TEST Company 2.
   3. Applies DB_SCRIPTS\Phase8A_Master_Up.sql to the TEST master.
   4. Provisions test accounts with random, never-printed passwords via the provisioning CLI.
   5. Starts the built API on http://localhost:5299 against the TEST master and checks HTTP behaviour.

 Usage (Windows PowerShell 5.1, from the solution folder, after building):
   powershell -ExecutionPolicy Bypass -File tests\StageA_SecurityTests.ps1 -BackupDir "C:\PCStoreCRM_Backups\<folder with the two .bak files>"
#>
param(
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [string]$Server = "(localdb)\MSSQLLocalDB",
    [int]$Port = 5299,
    [string]$ApiBin = '',
    [string]$DataDir = 'C:\PCStoreCRM_Backups\TestDBs'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$apiBin = if ($ApiBin) { $ApiBin } else { Join-Path $root 'Printcconnect.api\bin\Debug\net10.0' }
$apiDll = Join-Path $apiBin 'Printcconnect.api.dll'
$testMaster = 'PCStoreCRM_Master_StageATest'
$testTenant = 'PCStoreCRM_Tenant1_StageATest'
# Test database files location (-DataDir); use another drive if C: is low on space.
if (-not (Test-Path $apiDll)) { throw "Build the solution first: $apiDll not found." }

function Invoke-Sql([string]$db, [string]$query) {
    $ErrorActionPreference = 'Continue'
    if ($db -notlike '*_StageATest' -and $db -ne 'master') { throw "Refusing to run against non-test database '$db'." }
    $out = & sqlcmd -S $Server -E -I -b -W -h -1 -d $db -Q "SET NOCOUNT ON; $query" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "SQL failed on ${db}: $out" }
    return $out
}

# ---------- 1-3: isolated test databases ----------
New-Item -ItemType Directory -Force $dataDir | Out-Null
foreach ($pair in @(@($testMaster, 'PCStoreCRM_Master'), @($testTenant, 'PCStoreCRM_Tenant1'))) {
    $name = $pair[0]; $logical = $pair[1]
    Invoke-Sql 'master' "IF DB_ID('$name') IS NOT NULL BEGIN ALTER DATABASE [$name] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$name]; END" | Out-Null
    Invoke-Sql 'master' "RESTORE DATABASE [$name] FROM DISK=N'$BackupDir\$logical.bak' WITH MOVE N'$logical' TO N'$dataDir\$name.mdf', MOVE N'${logical}_log' TO N'$dataDir\${name}_log.ldf', CHECKSUM, REPLACE" | Out-Null
}
Invoke-Sql $testMaster @"
UPDATE dbo.CompanyDatabases SET DatabaseName = N'$testTenant' WHERE CompanyId = 1;
INSERT dbo.Companies (CompanyCode, CompanyName, IsActive, CreatedAt) VALUES ('TESTCO2', 'Test Company Two', 1, SYSUTCDATETIME());
INSERT dbo.CompanyDatabases (CompanyId, ServerName, DatabaseName, CredentialKey, IsActive)
SELECT CompanyId, N'$Server', N'$testTenant', N'TestCo2', 1 FROM dbo.Companies WHERE CompanyCode = 'TESTCO2';
"@ | Out-Null
$c2 = [int](Invoke-Sql $testMaster "SELECT CompanyId FROM dbo.Companies WHERE CompanyCode='TESTCO2'" | Select-Object -First 1).Trim()
& sqlcmd -S $Server -E -I -b -d $testMaster -i (Join-Path $root 'DB_SCRIPTS\Phase8A_Master_Up.sql') | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Migration script failed on test master." }
# Phase 8B+: apply every reviewed tenant script to the TEST tenant copy (idempotent).
foreach ($s in Get-ChildItem (Join-Path $root 'DB_SCRIPTS') -Filter 'Phase8*_Tenant_Up.sql' | Sort-Object Name) {
    & sqlcmd -S $Server -E -I -b -d $testTenant -i $s.FullName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Tenant script $($s.Name) failed on test tenant." }
}

# ---------- 4: provisioning (test accounts) ----------
$savedConn = $env:ConnectionStrings__MasterCrm
$env:ConnectionStrings__MasterCrm = "Server=$Server;Database=$testMaster;Trusted_Connection=True;TrustServerCertificate=True;"
function New-TestPassword { 'T' + [guid]::NewGuid().ToString('N').Substring(0, 14) + 'a9!' }
$pw = @{}
function Invoke-Provision([string[]]$provArgs) {
    $ErrorActionPreference = 'Continue'
    Push-Location $apiBin
    try { $o = & dotnet $apiDll provision @provArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { Pop-Location }
    return [pscustomobject]@{ Code = $code; Output = $o.Trim() }
}
function New-TestUser([string]$kind, [string]$email, [int]$company, [string]$role) {
    $p = New-TestPassword; $pw[$email] = $p; $env:PCSTORE_PROVISION_PASSWORD = $p
    if ($kind -eq 'super') { $r = Invoke-Provision @('create-super-admin', '--email', $email) }
    else { $r = Invoke-Provision @('create-company-user', '--email', $email, '--company', "$company", '--role', $role, '--display-name', $email) }
    Remove-Item Env:\PCSTORE_PROVISION_PASSWORD
    if ($r.Code -ne 0) { throw "Provisioning $email failed: $($r.Output)" }
}

$results = New-Object System.Collections.Generic.List[object]
function Assert-True([string]$name, [bool]$cond, [string]$detail = '') {
    $results.Add([pscustomobject]@{ Result = $(if ($cond) { 'PASS' } else { 'FAIL' }); Test = $name; Detail = $detail })
}

$hashBefore = Invoke-Sql $testMaster "SELECT PasswordHash FROM dbo.AspNetUsers WHERE NormalizedEmail = 'ADMIN@PCSTORE.LOCAL'"
$link1 = Invoke-Provision @('link-company-user', '--email', 'admin@pcstore.local', '--company', '1', '--role', 'Admin', '--display-name', 'Store Admin')
$link2 = Invoke-Provision @('link-company-user', '--email', 'admin@pcstore.local', '--company', '1', '--role', 'Admin')
$hashAfter = Invoke-Sql $testMaster "SELECT PasswordHash FROM dbo.AspNetUsers WHERE NormalizedEmail = 'ADMIN@PCSTORE.LOCAL'"
$userCount = (Invoke-Sql $testMaster "SELECT COUNT(*) FROM dbo.AspNetUsers WHERE NormalizedEmail = 'ADMIN@PCSTORE.LOCAL'").Trim()
Assert-True 'P1 link existing admin@pcstore.local as Company 1 Admin' ($link1.Code -eq 0) $link1.Output.Split("`n")[-1]
Assert-True 'P2 re-link is idempotent (no change)' ($link2.Code -eq 0 -and $link2.Output -match 'already') $link2.Output.Split("`n")[-1]
Assert-True 'P3 admin@pcstore.local password hash unchanged' ($hashBefore -eq $hashAfter)
Assert-True 'P4 admin@pcstore.local not duplicated' ($userCount -eq '1') "rows=$userCount"
$linkSa = Invoke-Provision @('link-company-user', '--email', 'nobody@nowhere.local', '--company', '1', '--role', 'Admin')
Assert-True 'P5 link refuses unknown account (never creates)' ($linkSa.Code -eq 2)

New-TestUser 'super' 'superadmin.test@platform.local' 0 ''
New-TestUser 'company' 'c1admin.test@pcstore.local' 1 'Admin'
New-TestUser 'company' 'c1manager.test@pcstore.local' 1 'Manager'
New-TestUser 'company' 'c1staff.test@pcstore.local' 1 'Staff'
New-TestUser 'company' 'c2admin.test@testco2.local' $c2 'Admin'
$dupSa = Invoke-Provision @('create-super-admin', '--email', 'admin@pcstore.local')
Assert-True 'P6 create-super-admin refuses existing email (no overwrite)' ($dupSa.Code -eq 2)
$linkSuper = Invoke-Provision @('link-company-user', '--email', 'superadmin.test@platform.local', '--company', '1', '--role', 'Admin')
Assert-True 'P7 Super Admin cannot be linked to a company' ($linkSuper.Code -eq 2)
$verify = Invoke-Provision @('verify')
Assert-True 'P8 verify: Company 1 has an active Admin' ($verify.Output -match 'Company 1: active Admin members = [1-9]')

# ---------- 5: HTTP tests against the TEST master ----------
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$api = Start-Process -FilePath 'dotnet' -ArgumentList "`"$apiDll`"" -WorkingDirectory $apiBin -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $env:TEMP 'stageA_api_out.log') -RedirectStandardError (Join-Path $env:TEMP 'stageA_api_err.log')
Add-Type -AssemblyName System.Net.Http
$http = New-Object System.Net.Http.HttpClient
$http.BaseAddress = [Uri]"http://localhost:$Port/"
try {
    $up = $false
    for ($i = 0; $i -lt 60 -and -not $up; $i++) {
        try { $up = $http.GetAsync('').Result.IsSuccessStatusCode } catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $up) { throw "API did not start. See $env:TEMP\stageA_api_err.log" }

    function Send([string]$method, [string]$path, [string]$token, [string]$json) {
        $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($method), $path)
        if ($token) { $req.Headers.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer', $token) }
        if ($json) { $req.Content = New-Object System.Net.Http.StringContent($json, [Text.Encoding]::UTF8, 'application/json') }
        $resp = $http.SendAsync($req).Result
        return [pscustomobject]@{ Status = [int]$resp.StatusCode; Body = $resp.Content.ReadAsStringAsync().Result }
    }
    function Login([string]$email) {
        $r = Send 'POST' 'login?useCookies=false' $null (@{ email = $email; password = $pw[$email] } | ConvertTo-Json)
        if ($r.Status -ne 200) { return $null }
        return ($r.Body | ConvertFrom-Json).accessToken
    }
    function Expect([string]$name, [int]$expected, $resp) { Assert-True $name ($resp.Status -eq $expected) "got $($resp.Status), expected $expected" }

    Expect 'H1 POST /register is closed' 404 (Send 'POST' 'register' $null '{"email":"x@y.z","password":"Aa1!aaaa"}')
    Expect 'H2 tenant route without token' 401 (Send 'GET' 'tenant/1/products' $null $null)

    $sa = Login 'superadmin.test@platform.local'; $a1 = Login 'c1admin.test@pcstore.local'
    $m1 = Login 'c1manager.test@pcstore.local'; $s1 = Login 'c1staff.test@pcstore.local'; $a2 = Login 'c2admin.test@testco2.local'
    Assert-True 'H3 all test accounts can log in' ($sa -and $a1 -and $m1 -and $s1 -and $a2)

    $me = (Send 'GET' 'auth/me' $a1 $null).Body | ConvertFrom-Json
    Assert-True 'H4 /auth/me for Company 1 Admin' ($me.companyId -eq 1 -and $me.tenantRole -eq 'Admin' -and $me.canAccessTenant) "companyId=$($me.companyId) role=$($me.tenantRole)"
    # KNOWN PRE-EXISTING (Phase 7) BUG: GET /orders returns 500 (JSON reference cycle Order->OrderItems->Order).
    # Unchanged handler; not called by WinForms. Fixed in Stage B. Here we assert only that authorization is GRANTED.
    $o1 = Send 'GET' 'tenant/1/orders' $a1 $null
    Assert-True 'H5 Company 1 Admin GET /tenant/1/orders (cycle bug fixed in Stage B)' ($o1.Status -eq 200) "got $($o1.Status)"
    foreach ($p in 'products', 'customers', 'inventory', 'inquiries', 'complaints', 'suppliers', 'reports/overview', 'reports/sales', 'reports/inventory', 'reports/complaints') {
        Expect "H5 Company 1 Admin GET /tenant/1/$p" 200 (Send 'GET' "tenant/1/$p" $a1 $null)
    }
    Expect 'H6 Company 1 Admin -> Company 2 customers (cross-tenant)' 403 (Send 'GET' "tenant/$c2/customers" $a1 $null)
    Expect 'H6b Company 2 Admin -> Company 1 customers (cross-tenant)' 403 (Send 'GET' 'tenant/1/customers' $a2 $null)
    Expect 'H6c Company 2 Admin -> own company products' 200 (Send 'GET' "tenant/$c2/products" $a2 $null)

    $meSa = (Send 'GET' 'auth/me' $sa $null).Body | ConvertFrom-Json
    Assert-True 'H7 /auth/me for Super Admin: no company' ($meSa.isSuperAdmin -and $null -eq $meSa.companyId -and -not $meSa.canAccessTenant)
    foreach ($p in 'customers', 'products', 'orders', 'inventory', 'inquiries', 'complaints', 'suppliers', 'reports/overview', 'reports/sales') {
        Expect "H8 Super Admin GET /tenant/1/$p" 403 (Send 'GET' "tenant/1/$p" $sa $null)
    }
    Expect 'H8b Super Admin GET /tenant/2/customers' 403 (Send 'GET' "tenant/$c2/customers" $sa $null)
    Expect 'H8c Super Admin POST /tenant/1/customers' 403 (Send 'POST' 'tenant/1/customers' $sa '{"customerName":"x"}')
    Expect 'H9 Super Admin POST /platform/devices' 200 (Send 'POST' 'platform/devices' $sa "{`"companyId`":$c2,`"deviceCode`":`"TEST-DEV-1`",`"deviceName`":`"Stage A test device`"}")
    Expect 'H9b Company Admin POST /platform/devices' 403 (Send 'POST' 'platform/devices' $a1 "{`"companyId`":1,`"deviceCode`":`"X`",`"deviceName`":`"X`"}")
    Expect 'H9c Old /companies route removed' 404 (Send 'POST' 'companies' $sa '{}')

    Expect 'H10 Staff GET products (availability)' 200 (Send 'GET' 'tenant/1/products' $s1 $null)
    Expect 'H10b Staff GET customers' 200 (Send 'GET' 'tenant/1/customers' $s1 $null)
    $o2 = Send 'GET' 'tenant/1/orders' $s1 $null
    Assert-True 'H10c Staff GET orders' ($o2.Status -eq 200) "got $($o2.Status)"
    Expect 'H10d Staff GET reports/sales (Sales screen)' 200 (Send 'GET' 'tenant/1/reports/sales' $s1 $null)
    Expect 'H10e Staff GET reports/overview (Admin only)' 403 (Send 'GET' 'tenant/1/reports/overview' $s1 $null)
    Expect 'H10f Staff POST product (Manager+)' 403 (Send 'POST' 'tenant/1/products' $s1 '{"productCode":"STAGEA-X","productName":"x","unitPrice":1}')
    Expect 'H10g Staff PUT inventory (Manager+)' 403 (Send 'PUT' 'tenant/1/inventory/1' $s1 '{"quantityOnHand":1,"reorderLevel":1}')
    Expect 'H10h Staff GET suppliers (Manager+)' 403 (Send 'GET' 'tenant/1/suppliers' $s1 $null)
    Expect 'H11 Manager GET suppliers' 200 (Send 'GET' 'tenant/1/suppliers' $m1 $null)
    Expect 'H11b Manager GET reports/overview (Admin only)' 403 (Send 'GET' 'tenant/1/reports/overview' $m1 $null)
    Expect 'H11c Manager POST product (test DB)' 200 (Send 'POST' 'tenant/1/products' $m1 '{"productCode":"STAGEA-TEST-1","productName":"Stage A test product","unitPrice":1,"isActive":true}')

    Invoke-Sql $testMaster "UPDATE dbo.Companies SET IsActive = 0 WHERE CompanyId = $c2" | Out-Null
    Expect 'H12 suspended company -> its Admin (same token)' 403 (Send 'GET' "tenant/$c2/products" $a2 $null)
    Invoke-Sql $testMaster "UPDATE dbo.Companies SET IsActive = 1 WHERE CompanyId = $c2" | Out-Null
    Expect 'H12b reactivated company -> access restored' 200 (Send 'GET' "tenant/$c2/products" $a2 $null)

    Invoke-Sql $testMaster "UPDATE dbo.AspNetUsers SET LockoutEnd = '9999-12-31' WHERE NormalizedEmail = 'C1STAFF.TEST@PCSTORE.LOCAL'" | Out-Null
    Expect 'H13 deactivated (locked) Staff, existing token' 403 (Send 'GET' 'tenant/1/products' $s1 $null)
    Assert-True 'H13b deactivated Staff cannot log in' ($null -eq (Login 'c1staff.test@pcstore.local'))
    Invoke-Sql $testMaster "UPDATE dbo.CompanyUsers SET IsActive = 0 WHERE UserId = (SELECT Id FROM dbo.AspNetUsers WHERE NormalizedEmail = 'C1MANAGER.TEST@PCSTORE.LOCAL')" | Out-Null
    Expect 'H14 inactive membership (Manager), existing token' 403 (Send 'GET' 'tenant/1/products' $m1 $null)

    $auditCount = [int](Invoke-Sql $testMaster "SELECT COUNT(*) FROM dbo.PlatformAuditLogs").Trim()
    Assert-True 'A1 audit entries written for provisioning and platform actions' ($auditCount -ge 7) "rows=$auditCount"
    $ErrorActionPreference = 'Continue'
    $tamper = & sqlcmd -S $Server -E -I -b -d $testMaster -Q "UPDATE dbo.PlatformAuditLogs SET Action = 'tampered'" 2>&1 | Out-String
    Assert-True 'A2 audit log rejects UPDATE' ($LASTEXITCODE -ne 0 -and $tamper -match 'append-only')
    $del = & sqlcmd -S $Server -E -I -b -d $testMaster -Q "DELETE FROM dbo.PlatformAuditLogs" 2>&1 | Out-String
    Assert-True 'A3 audit log rejects DELETE' ($LASTEXITCODE -ne 0 -and $del -match 'append-only')
}
finally {
    if ($api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force }
    $env:ConnectionStrings__MasterCrm = $savedConn
    Remove-Item Env:\ASPNETCORE_URLS -ErrorAction SilentlyContinue
    $http.Dispose()
}

$results | Format-Table -AutoSize | Out-String -Width 200
$failed = @($results | Where-Object Result -eq 'FAIL').Count
"TOTAL: $($results.Count)  PASSED: $($results.Count - $failed)  FAILED: $failed"
if ($failed -gt 0) { exit 1 }
