<#
 PC STORE CRM - PHASE 8 STAGE B INVENTORY / SALES TESTS (ISOLATED TEST DATABASES ONLY)

 Restores the given backups as PCStoreCRM_Master_StageBTest / PCStoreCRM_Tenant1_StageBTest,
 applies the reviewed Phase 8 scripts, provisions random-password test accounts, starts the API
 on http://localhost:5298 against the TEST copies, and checks stock behaviour end to end.
 Refuses to touch any database not named *_StageBTest. Real databases are never used.

 Usage:
   powershell -ExecutionPolicy Bypass -File tests\StageB_InventoryTests.ps1 -BackupDir "<folder with the two .bak files>" [-ApiBin <api build folder>]
#>
param(
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [string]$Server = "(localdb)\MSSQLLocalDB",
    [int]$Port = 5298,
    [string]$ApiBin = '',
    [string]$DataDir = 'C:\PCStoreCRM_Backups\TestDBs'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $ApiBin) { $ApiBin = Join-Path $root 'Printcconnect.api\bin\Debug\net10.0' }
$apiDll = Join-Path $ApiBin 'Printcconnect.api.dll'
$testMaster = 'PCStoreCRM_Master_StageBTest'
$testTenant = 'PCStoreCRM_Tenant1_StageBTest'
# Test database files location (-DataDir); use another drive if C: is low on space.
if (-not (Test-Path $apiDll)) { throw "API build not found: $apiDll" }

function Invoke-Sql([string]$db, [string]$query) {
    $ErrorActionPreference = 'Continue'
    if ($db -notlike '*_StageBTest' -and $db -ne 'master') { throw "Refusing to run against non-test database '$db'." }
    $out = & sqlcmd -S $Server -E -I -b -W -h -1 -d $db -Q "SET NOCOUNT ON; $query" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "SQL failed on ${db}: $out" }
    return $out
}
function Scalar([string]$query) { return ((Invoke-Sql $testTenant $query) | Select-Object -First 1).ToString().Trim() }

# ---------- isolated databases ----------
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
$c2 = [int]((Invoke-Sql $testMaster "SELECT CompanyId FROM dbo.Companies WHERE CompanyCode='TESTCO2'") | Select-Object -First 1).Trim()
& sqlcmd -S $Server -E -I -b -d $testMaster -i (Join-Path $root 'DB_SCRIPTS\Phase8A_Master_Up.sql') | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Master script failed on test master." }

# Historical baseline BEFORE the tenant migration (original columns only).
$histOrdersBefore = Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, Status))) FROM dbo.Orders"
$histItemsBefore  = Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))) FROM dbo.OrderItems"
$histInvBefore    = Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(InventoryId, ProductId, QuantityOnHand, ReorderLevel, LastUpdatedAt))) FROM dbo.Inventories"
$maxOrderBefore   = [int](Scalar "SELECT ISNULL(MAX(OrderId),0) FROM dbo.Orders")
$stockPositive    = [int](Scalar "SELECT COUNT(*) FROM dbo.Inventories WHERE QuantityOnHand > 0")
# Orders that already carried an idempotency key before this migration (real Stage B sales in newer backups).
$keyedBefore = [int](Scalar "IF COL_LENGTH('dbo.Orders','ClientRequestId') IS NULL SELECT 0 ELSE EXEC('SELECT COUNT(*) FROM dbo.Orders WHERE ClientRequestId IS NOT NULL')")

& sqlcmd -S $Server -E -I -b -d $testTenant -i (Join-Path $root 'DB_SCRIPTS\Phase8B_Tenant_Up.sql') | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Tenant Phase8B script failed on test tenant." }

$results = New-Object System.Collections.Generic.List[object]
function Assert-True([string]$name, [bool]$cond, [string]$detail = '') {
    $results.Add([pscustomobject]@{ Result = $(if ($cond) { 'PASS' } else { 'FAIL' }); Test = $name; Detail = $detail })
}

# ---------- migration checks ----------
Assert-True 'M1 historical Orders unchanged by migration' ($histOrdersBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, Status))) FROM dbo.Orders"))
Assert-True 'M2 historical OrderItems unchanged by migration' ($histItemsBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))) FROM dbo.OrderItems"))
Assert-True 'M3 Inventories unchanged by migration (no retroactive deduction)' ($histInvBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(InventoryId, ProductId, QuantityOnHand, ReorderLevel, LastUpdatedAt))) FROM dbo.Inventories"))
$opening = [int](Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE MovementType='OpeningBalance'")
Assert-True 'M4 one OpeningBalance per stocked product' ($opening -eq $stockPositive) "opening=$opening stocked=$stockPositive"
$recon = "SELECT COUNT(*) FROM dbo.Inventories i LEFT JOIN (SELECT ProductId, SUM(QuantityChange) t FROM dbo.StockMovements WHERE Bucket='Available' GROUP BY ProductId) m ON m.ProductId=i.ProductId WHERE i.QuantityOnHand <> ISNULL(m.t,0)"
Assert-True 'M5 ledger reconciles with Inventories after migration' ((Scalar $recon) -eq '0')
Assert-True 'M6 migration did not assign ClientRequestId to any existing order' ([int](Scalar "SELECT COUNT(*) FROM dbo.Orders WHERE ClientRequestId IS NOT NULL") -eq $keyedBefore) "keyedBefore=$keyedBefore"
$maxMoveAfterMigration = [long](Scalar "SELECT ISNULL(MAX(StockMovementId),0) FROM dbo.StockMovements")
& sqlcmd -S $Server -E -I -b -d $testTenant -i (Join-Path $root 'DB_SCRIPTS\Phase8B_Tenant_Up.sql') | Out-Null
Assert-True 'M7 tenant script is idempotent (re-run is a no-op)' ($LASTEXITCODE -eq 0 -and [int](Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE MovementType='OpeningBalance'") -eq $opening)

# Later stages (8C+) are applied on top so the current API build runs against its schema.
foreach ($s in Get-ChildItem (Join-Path $root 'DB_SCRIPTS') -Filter 'Phase8*_Tenant_Up.sql' | Where-Object Name -ne 'Phase8B_Tenant_Up.sql' | Sort-Object Name) {
    & sqlcmd -S $Server -E -I -b -d $testTenant -i $s.FullName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Tenant script $($s.Name) failed on test tenant." }
}

# ---------- provisioning ----------
$env:ConnectionStrings__MasterCrm = "Server=$Server;Database=$testMaster;Trusted_Connection=True;TrustServerCertificate=True;"
$pw = @{}
function Invoke-Provision([string[]]$provArgs) {
    $ErrorActionPreference = 'Continue'
    Push-Location $ApiBin
    try { $o = & dotnet $apiDll provision @provArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { Pop-Location }
    return [pscustomobject]@{ Code = $code; Output = $o.Trim() }
}
function New-TestUser([string]$kind, [string]$email, [int]$company, [string]$role) {
    $p = 'T' + [guid]::NewGuid().ToString('N').Substring(0, 14) + 'a9!'; $pw[$email] = $p; $env:PCSTORE_PROVISION_PASSWORD = $p
    if ($kind -eq 'super') { $r = Invoke-Provision @('create-super-admin', '--email', $email) }
    else { $r = Invoke-Provision @('create-company-user', '--email', $email, '--company', "$company", '--role', $role, '--display-name', "Test $role") }
    Remove-Item Env:\PCSTORE_PROVISION_PASSWORD
    if ($r.Code -ne 0) { throw "Provisioning $email failed: $($r.Output)" }
}
New-TestUser 'super' 'superadmin.b@platform.local' 0 ''
New-TestUser 'company' 'manager.b@pcstore.local' 1 'Manager'
New-TestUser 'company' 'staff.b@pcstore.local' 1 'Staff'
New-TestUser 'company' 'admin2.b@testco2.local' $c2 'Admin'

# ---------- API ----------
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$api = Start-Process -FilePath 'dotnet' -ArgumentList "`"$apiDll`"" -WorkingDirectory $ApiBin -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $env:TEMP 'stageB_api_out.log') -RedirectStandardError (Join-Path $env:TEMP 'stageB_api_err.log')
Add-Type -AssemblyName System.Net.Http
[System.Net.ServicePointManager]::DefaultConnectionLimit = 64   # .NET Framework default is 2; needed for real concurrency
$http = New-Object System.Net.Http.HttpClient
$http.BaseAddress = [Uri]"http://localhost:$Port/"
$http.Timeout = [TimeSpan]::FromSeconds(60)
$testTrigger = $false
try {
    $up = $false
    for ($i = 0; $i -lt 60 -and -not $up; $i++) { try { $up = $http.GetAsync('').Result.IsSuccessStatusCode } catch { Start-Sleep -Milliseconds 500 } }
    if (-not $up) { throw "API did not start. See $env:TEMP\stageB_api_err.log" }

    function New-Req([string]$method, [string]$path, [string]$token, [string]$json) {
        $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($method), $path)
        if ($token) { $req.Headers.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer', $token) }
        if ($json) { $req.Content = New-Object System.Net.Http.StringContent($json, [Text.Encoding]::UTF8, 'application/json') }
        return $req
    }
    function Send([string]$method, [string]$path, [string]$token, [string]$json) {
        $resp = $http.SendAsync((New-Req $method $path $token $json)).Result
        $body = $resp.Content.ReadAsStringAsync().Result
        $obj = $null; try { $obj = $body | ConvertFrom-Json } catch { }
        return [pscustomobject]@{ Status = [int]$resp.StatusCode; Body = $body; Json = $obj }
    }
    function Send-Parallel([object[]]$requests) {
        $tasks = @($requests | ForEach-Object { $http.SendAsync($_) })
        [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]$tasks)
        return @($tasks | ForEach-Object { [pscustomobject]@{ Status = [int]$_.Result.StatusCode; Body = $_.Result.Content.ReadAsStringAsync().Result } })
    }
    function Login([string]$email) {
        $r = Send 'POST' 'login?useCookies=false' $null (@{ email = $email; password = $pw[$email] } | ConvertTo-Json)
        if ($r.Status -ne 200) { return $null }; return $r.Json.accessToken
    }
    function OrderJson([int]$customer, [object[]]$lines, [string]$key) {
        $items = ($lines | ForEach-Object { "{`"productId`":$($_[0]),`"quantity`":$($_[1])}" }) -join ','
        $k = if ($key) { ",`"clientRequestId`":`"$key`"" } else { '' }
        return "{`"customerId`":$customer,`"items`":[$items]$k}"
    }
    function Stock([int]$productId) { return [decimal](Scalar "SELECT ISNULL((SELECT QuantityOnHand FROM dbo.Inventories WHERE ProductId=$productId), -1)") }
    function OrderCount { return [int](Scalar "SELECT COUNT(*) FROM dbo.Orders") }

    $mgr = Login 'manager.b@pcstore.local'; $staff = Login 'staff.b@pcstore.local'
    $sa = Login 'superadmin.b@platform.local'; $adm2 = Login 'admin2.b@testco2.local'
    Assert-True 'S0 test accounts log in' ($mgr -and $staff -and $sa -and $adm2)
    $cust = [int](Scalar "SELECT MIN(CustomerId) FROM dbo.Customers")

    # Test products, each with stock 5 set through the API (recorded as StockCreated movements).
    $prod = @{}
    foreach ($code in 'A','B','C','D','E','F','G','H','I','J','K','L') {
        $r = Send 'POST' 'tenant/1/products' $mgr "{`"productCode`":`"STAGEB-$code`",`"productName`":`"Stage B test $code`",`"unitPrice`":100,`"isActive`":true}"
        if ($r.Status -ne 200) { throw "create product $code failed: $($r.Status) $($r.Body)" }
        $prod[$code] = [int]$r.Json.productId
        if ($code -ne 'D') {
            $s = Send 'PUT' "tenant/1/inventory/$($prod[$code])" $mgr '{"quantityOnHand":5,"reorderLevel":1}'
            if ($s.Status -ne 200) { throw "set stock $code failed: $($s.Status) $($s.Body)" }
        }
    }
    Assert-True 'S0b Set Stock recorded as StockCreated movement (+5, 0->5)' ((Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE ProductId=$($prod['A']) AND MovementType='StockCreated' AND QuantityChange=5 AND QuantityBefore=0 AND QuantityAfter=5") -eq '1')

    # 1. Stock 5, purchase 3 -> success, remaining 2
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['A'], 3)) ([guid]::NewGuid()))
    Assert-True 'T1 stock 5, buy 3 -> 200' ($r.Status -eq 200) "got $($r.Status) $($r.Body)"
    Assert-True 'T1b response remainingStock = 2' ($r.Json.items[0].remainingStock -eq 2) "$($r.Json.items[0].remainingStock)"
    Assert-True 'T1c database stock = 2' ((Stock $prod['A']) -eq 2)
    $oid = $r.Json.orderId
    $mv = Invoke-Sql $testTenant "SELECT CONCAT(MovementType,'|',QuantityChange,'|',QuantityBefore,'|',QuantityAfter,'|',OrderId,'|',PerformedByName,'|',CASE WHEN PerformedByUserId IS NULL THEN 'nouser' ELSE 'user' END) FROM dbo.StockMovements WHERE OrderId=$oid"
    Assert-True 'T1d Sale movement: -3, 5->2, order, user' (($mv | Select-Object -First 1).Trim() -eq "Sale|-3.00|5.00|2.00|$oid|Test Staff|user") "$mv"
    Assert-True 'T1e order recorded as Paid with snapshot price' ((Scalar "SELECT CONCAT(o.Status,'|',oi.Quantity,'|',oi.UnitPrice,'|',o.TotalAmount) FROM dbo.Orders o JOIN dbo.OrderItems oi ON oi.OrderId=o.OrderId WHERE o.OrderId=$oid") -eq 'Paid|3|100.00|300.00')

    # 2. Stock 5, purchase 10 -> rejected, remaining 5
    $before = OrderCount
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['B'], 10)) ([guid]::NewGuid()))
    Assert-True 'T2 stock 5, buy 10 -> 409' ($r.Status -eq 409) "got $($r.Status)"
    Assert-True 'T2b exact message' ($r.Json.message -eq 'Insufficient Stock. Available: 5. Requested: 10.') "$($r.Json.message)"
    Assert-True 'T2c structured requested/available' ($r.Json.error -eq 'InsufficientStock' -and $r.Json.items[0].requested -eq 10 -and $r.Json.items[0].available -eq 5)
    Assert-True 'T2d stock still 5, no order, no movement' ((Stock $prod['B']) -eq 5 -and (OrderCount) -eq $before -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE ProductId=$($prod['B']) AND MovementType='Sale'") -eq '0')

    # 3. Stock 5, purchase 5 -> success, remaining 0
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['C'], 5)) ([guid]::NewGuid()))
    Assert-True 'T3 stock 5, buy 5 -> 200, remaining 0' ($r.Status -eq 200 -and (Stock $prod['C']) -eq 0 -and $r.Json.items[0].remainingStock -eq 0) "got $($r.Status)"

    # 4. Stock 0, purchase 1 -> rejected (also: product with no inventory row)
    $before = OrderCount
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['C'], 1)) ([guid]::NewGuid()))
    Assert-True 'T4 stock 0, buy 1 -> 409 Available: 0' ($r.Status -eq 409 -and $r.Json.message -eq 'Insufficient Stock. Available: 0. Requested: 1.') "$($r.Status) $($r.Json.message)"
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['D'], 1)) ([guid]::NewGuid()))
    Assert-True 'T4b product without inventory row -> 409 Available: 0' ($r.Status -eq 409 -and $r.Json.items[0].available -eq 0)
    Assert-True 'T4c no orders created' ((OrderCount) -eq $before)

    # 5. Invalid quantities and products
    $before = OrderCount
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['E'], -2)) ([guid]::NewGuid()))
    Assert-True 'T5 negative quantity -> 400 InvalidQuantity' ($r.Status -eq 400 -and $r.Json.error -eq 'InvalidQuantity') "$($r.Status) $($r.Body)"
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['E'], 0)) ([guid]::NewGuid()))
    Assert-True 'T5b zero quantity -> 400' ($r.Status -eq 400 -and $r.Json.error -eq 'InvalidQuantity')
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@(999999, 1)) ([guid]::NewGuid()))
    Assert-True 'T5c unknown product -> 400 ProductNotFound' ($r.Status -eq 400 -and $r.Json.error -eq 'ProductNotFound')
    Send 'DELETE' "tenant/1/products/$($prod['E'])" $mgr $null | Out-Null
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['E'], 1)) ([guid]::NewGuid()))
    Assert-True 'T5d archived product -> 400 ProductInactive' ($r.Status -eq 400 -and $r.Json.error -eq 'ProductInactive')
    $r = Send 'POST' 'tenant/1/orders' $staff "{`"customerId`":$cust,`"items`":[]}"
    Assert-True 'T5e empty order -> 400 NoItems' ($r.Status -eq 400 -and $r.Json.error -eq 'NoItems')
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson 99999999 @(,@($prod['F'], 1)) ([guid]::NewGuid()))
    Assert-True 'T5f unknown customer -> 400' ($r.Status -eq 400 -and $r.Json.error -eq 'CustomerNotFound')
    Assert-True 'T5g no orders created, stock E unchanged' ((OrderCount) -eq $before -and (Stock $prod['E']) -eq 5)

    # 6. Duplicate request -> no duplicate deduction (sequential and concurrent)
    $key = [guid]::NewGuid()
    $r1 = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['F'], 2)) $key)
    $r2 = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['F'], 2)) $key)
    Assert-True 'T6 duplicate submit returns the same order, duplicate=true' ($r1.Status -eq 200 -and $r2.Status -eq 200 -and $r2.Json.duplicate -eq $true -and $r2.Json.orderId -eq $r1.Json.orderId)
    Assert-True 'T6b stock deducted once (5 -> 3), one Sale movement' ((Stock $prod['F']) -eq 3 -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE ProductId=$($prod['F']) AND MovementType='Sale'") -eq '1')
    $key2 = [guid]::NewGuid()
    $reqs = 1..6 | ForEach-Object { New-Req 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['G'], 1)) $key2) }
    $par = Send-Parallel $reqs
    Assert-True 'T6c 6 concurrent duplicates -> all 200' (@($par | Where-Object Status -eq 200).Count -eq 6) (($par | ForEach-Object Status) -join ',')
    Assert-True 'T6d concurrent duplicates -> exactly one order, stock 4' ((Scalar "SELECT COUNT(*) FROM dbo.Orders WHERE ClientRequestId='$key2'") -eq '1' -and (Stock $prod['G']) -eq 4)

    # 7. Concurrent purchases cannot oversell
    $reqs = 1..10 | ForEach-Object { New-Req 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['H'], 1)) ([guid]::NewGuid())) }
    $par = Send-Parallel $reqs
    $ok = @($par | Where-Object Status -eq 200).Count; $conf = @($par | Where-Object Status -eq 409).Count
    Assert-True 'T7 10 concurrent x1 on stock 5 -> exactly 5 succeed, 5 rejected' ($ok -eq 5 -and $conf -eq 5) "200=$ok 409=$conf other=$((@($par | Where-Object { $_.Status -notin 200,409 }) | ForEach-Object Status) -join ',')"
    Assert-True 'T7b stock = 0 and exactly 5 Sale movements' ((Stock $prod['H']) -eq 0 -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE ProductId=$($prod['H']) AND MovementType='Sale'") -eq '5')
    $reqs = 1..2 | ForEach-Object { New-Req 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['I'], 3)) ([guid]::NewGuid())) }
    $par = Send-Parallel $reqs
    Assert-True 'T7c 2 concurrent x3 on stock 5 -> exactly one succeeds, stock 2' (@($par | Where-Object Status -eq 200).Count -eq 1 -and (Stock $prod['I']) -eq 2) (($par | ForEach-Object Status) -join ',')

    # Multi-line atomicity: one short line rejects the whole order and leaves the other line untouched.
    $before = OrderCount
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(@($prod['K'], 2), @($prod['L'], 9)) ([guid]::NewGuid()))
    Assert-True 'T7d multi-line with one shortage -> 409, K and L untouched, no order' ($r.Status -eq 409 -and (Stock $prod['K']) -eq 5 -and (Stock $prod['L']) -eq 5 -and (OrderCount) -eq $before)

    # 8. Failed database transaction -> no partial order or stock update (simulated in the TEST DB only)
    $before = OrderCount
    Invoke-Sql $testTenant "EXEC(N'CREATE TRIGGER dbo.TR_TEST_FailMovement ON dbo.StockMovements AFTER INSERT AS IF EXISTS (SELECT 1 FROM inserted WHERE ProductId = $($prod['J'])) THROW 50999, ''Simulated failure (Stage B test)'', 1;')" | Out-Null
    $testTrigger = $true
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['J'], 2)) ([guid]::NewGuid()))
    Assert-True 'T8 failure while writing ledger -> 500' ($r.Status -eq 500) "got $($r.Status)"
    Assert-True 'T8b no partial order, stock still 5, no movement' ((OrderCount) -eq $before -and (Stock $prod['J']) -eq 5 -and (Scalar "SELECT COUNT(*) FROM dbo.OrderItems WHERE ProductId=$($prod['J'])") -eq '0' -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE ProductId=$($prod['J']) AND MovementType='Sale'") -eq '0')
    Invoke-Sql $testTenant "DROP TRIGGER dbo.TR_TEST_FailMovement" | Out-Null
    $testTrigger = $false
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust @(,@($prod['J'], 2)) ([guid]::NewGuid()))
    Assert-True 'T8c after the fault is removed the same sale succeeds (5 -> 3)' ($r.Status -eq 200 -and (Stock $prod['J']) -eq 3)

    # Manual adjustment is audited
    $s = Send 'PUT' "tenant/1/inventory/$($prod['A'])" $mgr '{"quantityOnHand":7,"reorderLevel":1,"reason":"Cycle count"}'
    Assert-True 'T8d Set Stock 2 -> 7 recorded as Adjustment +5 with reason' ($s.Status -eq 200 -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE ProductId=$($prod['A']) AND MovementType='Adjustment' AND QuantityChange=5 AND QuantityBefore=2 AND QuantityAfter=7 AND Reason='Cycle count'") -eq '1')
    $s = Send 'PUT' "tenant/1/inventory/$($prod['A'])" $mgr '{"quantityOnHand":2.5,"reorderLevel":1}'
    Assert-True 'T8e fractional stock rejected (400)' ($s.Status -eq 400)

    # 9. Historical orders unchanged
    Assert-True 'T9 historical Orders unchanged' ($histOrdersBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, Status))) FROM dbo.Orders WHERE OrderId <= $maxOrderBefore"))
    Assert-True 'T9b historical OrderItems unchanged' ($histItemsBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))) FROM dbo.OrderItems WHERE OrderId <= $maxOrderBefore"))
    Assert-True 'T9c tests created no movement against a pre-existing order' ((Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE OrderId <= $maxOrderBefore AND StockMovementId > $maxMoveAfterMigration") -eq '0')
    $nonTestInv = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(InventoryId, ProductId, QuantityOnHand, ReorderLevel, LastUpdatedAt))) FROM dbo.Inventories WHERE ProductId NOT IN (SELECT ProductId FROM dbo.Products WHERE ProductCode LIKE 'STAGEB-%')"
    Assert-True 'T9d pre-existing inventory rows unchanged' ($histInvBefore -eq (Scalar $nonTestInv))

    # 10. Stage A security still enforced on the sales endpoints
    $r = Send 'POST' 'tenant/1/orders' $sa (OrderJson $cust @(,@($prod['K'], 1)) ([guid]::NewGuid()))
    Assert-True 'T10 Super Admin cannot create tenant orders (403)' ($r.Status -eq 403)
    $r = Send 'POST' 'tenant/1/orders' $adm2 (OrderJson $cust @(,@($prod['K'], 1)) ([guid]::NewGuid()))
    Assert-True 'T10b other company Admin cannot sell in Company 1 (403)' ($r.Status -eq 403)
    $r = Send 'POST' 'tenant/1/orders' $null (OrderJson $cust @(,@($prod['K'], 1)) ([guid]::NewGuid()))
    Assert-True 'T10c anonymous -> 401' ($r.Status -eq 401)
    Assert-True 'T10d Staff cannot read movement history (403), Manager can (200)' ((Send 'GET' 'tenant/1/stock-movements' $staff $null).Status -eq 403 -and (Send 'GET' "tenant/1/stock-movements?productId=$($prod['A'])" $mgr $null).Status -eq 200)
    Assert-True 'T10e stock K unchanged by rejected callers' ((Stock $prod['K']) -eq 5)
    Assert-True 'T10f GET /orders works (cycle bug fixed)' ((Send 'GET' 'tenant/1/orders' $staff $null).Status -eq 200)

    # Global invariants
    Assert-True 'G1 ledger reconciles with Inventories for every product' ((Scalar $recon) -eq '0')
    Assert-True 'G2 no negative stock anywhere' ((Scalar "SELECT COUNT(*) FROM dbo.Inventories WHERE QuantityOnHand < 0") -eq '0')
    $ErrorActionPreference = 'Continue'
    $tamper = & sqlcmd -S $Server -E -I -b -d $testTenant -Q "UPDATE dbo.StockMovements SET QuantityChange = 1" 2>&1 | Out-String
    Assert-True 'G3 ledger rejects UPDATE (append-only)' ($LASTEXITCODE -ne 0 -and $tamper -match 'append-only')
    $neg = & sqlcmd -S $Server -E -I -b -d $testTenant -Q "UPDATE dbo.Inventories SET QuantityOnHand = -1 WHERE ProductId = $($prod['K'])" 2>&1 | Out-String
    Assert-True 'G4 database rejects negative stock (CHECK constraint)' ($LASTEXITCODE -ne 0 -and $neg -match 'CK_Inventories_QuantityOnHand_NonNegative')
    $ErrorActionPreference = 'Stop'
}
finally {
    if ($testTrigger) { try { Invoke-Sql $testTenant "DROP TRIGGER dbo.TR_TEST_FailMovement" | Out-Null } catch { } }
    if ($api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force }
    Remove-Item Env:\ConnectionStrings__MasterCrm -ErrorAction SilentlyContinue
    Remove-Item Env:\ASPNETCORE_URLS -ErrorAction SilentlyContinue
    $http.Dispose()
}

$results | Format-Table -AutoSize | Out-String -Width 220
$failed = @($results | Where-Object Result -eq 'FAIL').Count
"TOTAL: $($results.Count)  PASSED: $($results.Count - $failed)  FAILED: $failed"
if ($failed -gt 0) { exit 1 }
