<#
 PC STORE CRM - PHASE 8 STAGE C BRANCH / TRANSFER TESTS (ISOLATED TEST DATABASES ONLY)

 Restores the given backups as PCStoreCRM_Master_StageCTest / PCStoreCRM_Tenant1_StageCTest, applies the
 reviewed Phase 8 scripts, provisions random-password test accounts, starts the API on http://localhost:5297
 against the TEST copies, and checks branch management, branch stock, branch sales and transfers.
 Refuses to touch any database not named *_StageCTest.

 Usage:
   powershell -ExecutionPolicy Bypass -File tests\StageC_BranchTransferTests.ps1 -BackupDir "<folder with the two .bak files>" [-ApiBin <api build folder>]
#>
param(
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [string]$Server = "(localdb)\MSSQLLocalDB",
    [int]$Port = 5297,
    [string]$ApiBin = '',
    [string]$DataDir = 'C:\PCStoreCRM_Backups\TestDBs'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $ApiBin) { $ApiBin = Join-Path $root 'Printcconnect.api\bin\Debug\net10.0' }
$apiDll = Join-Path $ApiBin 'Printcconnect.api.dll'
$testMaster = 'PCStoreCRM_Master_StageCTest'
$testTenant = 'PCStoreCRM_Tenant1_StageCTest'
# Test database files location (-DataDir); use another drive if C: is low on space.
if (-not (Test-Path $apiDll)) { throw "API build not found: $apiDll" }

function Invoke-Sql([string]$db, [string]$query) {
    $ErrorActionPreference = 'Continue'
    if ($db -notlike '*_StageCTest' -and $db -ne 'master') { throw "Refusing to run against non-test database '$db'." }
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
if ($LASTEXITCODE -ne 0) { throw "Master script failed." }
# Everything before Stage C (8B is idempotent if the backup already has it).
& sqlcmd -S $Server -E -I -b -d $testTenant -i (Join-Path $root 'DB_SCRIPTS\Phase8B_Tenant_Up.sql') | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Phase8B script failed." }

# ---------- baseline before Stage C ----------
$invSig    = "SELECT CONCAT(COUNT(*), ':', ISNULL(SUM(QuantityOnHand),0), ':', CHECKSUM_AGG(BINARY_CHECKSUM(InventoryId, ProductId, QuantityOnHand, ReorderLevel, LastUpdatedAt))) FROM dbo.Inventories"
$ordSig    = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, Status, ClientRequestId))) FROM dbo.Orders"
$itemSig   = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))) FROM dbo.OrderItems"
$ledgerSig = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(StockMovementId, ProductId, MovementType, QuantityChange, QuantityBefore, QuantityAfter, OrderId, SourceId)))  FROM dbo.StockMovements"
$invBefore = Scalar $invSig; $ordBefore = Scalar $ordSig; $itemBefore = Scalar $itemSig; $ledgerBefore = Scalar $ledgerSig
$maxOrderBefore = [int](Scalar "SELECT ISNULL(MAX(OrderId),0) FROM dbo.Orders")
$maxMoveBefore = [long](Scalar "SELECT ISNULL(MAX(StockMovementId),0) FROM dbo.StockMovements")
$companyTotalBefore = [decimal](Scalar "SELECT ISNULL(SUM(QuantityOnHand),0) FROM dbo.Inventories")

$preMigrated = (Scalar "SELECT CASE WHEN OBJECT_ID('dbo.Branches') IS NULL THEN 0 ELSE 1 END") -eq '1'
$branchSigSql = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(BranchId, BranchCode, IsActive)))  FROM dbo.Branches"
$binvSigSql = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(BranchId, ProductId, Bucket, Quantity))) FROM dbo.BranchInventories"
if ($preMigrated) { $branchSigBefore = Scalar $branchSigSql; $binvSigBefore = Scalar $binvSigSql }
& sqlcmd -S $Server -E -I -b -d $testTenant -i (Join-Path $root 'DB_SCRIPTS\Phase8C_Tenant_Up.sql') | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Phase8C script failed on test tenant." }

$results = New-Object System.Collections.Generic.List[object]
function Assert-True([string]$name, [bool]$cond, [string]$detail = '') {
    $results.Add([pscustomobject]@{ Result = $(if ($cond) { 'PASS' } else { 'FAIL' }); Test = $name; Detail = $detail })
}
$branchRecon = @"
SELECT COUNT(*) FROM dbo.BranchInventories b
LEFT JOIN (SELECT ISNULL(BranchId,1) BranchId, ProductId, Bucket, SUM(QuantityChange) t FROM dbo.StockMovements GROUP BY ISNULL(BranchId,1), ProductId, Bucket) m
  ON m.BranchId=b.BranchId AND m.ProductId=b.ProductId AND m.Bucket=b.Bucket
WHERE b.Quantity <> ISNULL(m.t,0)
"@
$ledgerNoBalance = @"
SELECT COUNT(*) FROM (SELECT ISNULL(BranchId,1) BranchId, ProductId, Bucket, SUM(QuantityChange) t FROM dbo.StockMovements GROUP BY ISNULL(BranchId,1), ProductId, Bucket) m
WHERE m.t <> 0 AND NOT EXISTS (SELECT 1 FROM dbo.BranchInventories b WHERE b.BranchId=m.BranchId AND b.ProductId=m.ProductId AND b.Bucket=m.Bucket)
"@
$companyRecon = "SELECT COUNT(*) FROM dbo.Inventories i LEFT JOIN (SELECT ProductId, SUM(Quantity) t FROM dbo.BranchInventories WHERE Bucket='Available' GROUP BY ProductId) b ON b.ProductId=i.ProductId WHERE i.QuantityOnHand <> ISNULL(b.t,0)"
$stageBRecon = "SELECT COUNT(*) FROM dbo.Inventories i LEFT JOIN (SELECT ProductId, SUM(QuantityChange) t FROM dbo.StockMovements WHERE Bucket='Available' GROUP BY ProductId) m ON m.ProductId=i.ProductId WHERE i.QuantityOnHand <> ISNULL(m.t,0)"

# ---------- migration checks ----------
Assert-True 'M1 Inventories (company totals) unchanged by migration' ($invBefore -eq (Scalar $invSig)) "$invBefore"
Assert-True 'M2 company-wide stock total before = after' ($companyTotalBefore -eq [decimal](Scalar "SELECT SUM(Quantity) FROM dbo.BranchInventories WHERE Bucket='Available'")) "total=$companyTotalBefore"
if ($preMigrated) { Assert-True 'M3 (backup already at Stage C) branches unchanged, MAIN = ID 1' ($branchSigBefore -eq (Scalar $branchSigSql) -and (Scalar "SELECT BranchCode FROM dbo.Branches WHERE BranchId=1") -eq 'MAIN') }
else { Assert-True 'M3 MAIN branch created with ID 1 (only branch)' ((Scalar "SELECT CONCAT(COUNT(*), ':', MIN(BranchId), ':', MIN(BranchCode), ':', MIN(CAST(IsActive AS int))) FROM dbo.Branches") -eq '1:1:MAIN:1') }
if ($preMigrated) { Assert-True 'M4 (backup already at Stage C) branch stock unchanged by re-applying Phase8C' ($binvSigBefore -eq (Scalar $binvSigSql)) }
else { Assert-True 'M4 one MAIN stock row per inventory row, equal quantities' ((Scalar "SELECT COUNT(*) FROM dbo.Inventories i LEFT JOIN dbo.BranchInventories b ON b.ProductId=i.ProductId AND b.BranchId=1 AND b.Bucket='Available' WHERE b.Quantity IS NULL OR b.Quantity <> i.QuantityOnHand") -eq '0' -and (Scalar "SELECT COUNT(*) FROM dbo.BranchInventories") -eq (Scalar "SELECT COUNT(*) FROM dbo.Inventories")) }
if ($preMigrated) { Assert-True 'M5 (backup already at Stage C) movement history untouched' ($ledgerBefore -eq (Scalar $ledgerSig)) }
else { Assert-True 'M5 movement history untouched, no duplicate opening balances' ($ledgerBefore -eq (Scalar $ledgerSig) -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE BranchId IS NOT NULL") -eq '0') }
Assert-True 'M6 historical Orders/OrderItems unchanged; BranchId NULL' ($ordBefore -eq (Scalar $ordSig) -and $itemBefore -eq (Scalar $itemSig) -and (Scalar "SELECT COUNT(*) FROM dbo.Orders WHERE BranchId IS NOT NULL") -eq '0')
Assert-True 'M7 branch stock reconciles with the ledger' ((Scalar $branchRecon) -eq '0' -and (Scalar $ledgerNoBalance) -eq '0')
& sqlcmd -S $Server -E -I -b -d $testTenant -i (Join-Path $root 'DB_SCRIPTS\Phase8C_Tenant_Up.sql') | Out-Null
if ($preMigrated) { Assert-True 'M8 Phase8C script is idempotent' ($LASTEXITCODE -eq 0 -and $branchSigBefore -eq (Scalar $branchSigSql) -and $binvSigBefore -eq (Scalar $binvSigSql)) }
else { Assert-True 'M8 Phase8C script is idempotent' ($LASTEXITCODE -eq 0 -and (Scalar "SELECT COUNT(*) FROM dbo.Branches") -eq '1' -and (Scalar "SELECT COUNT(*) FROM dbo.BranchInventories") -eq (Scalar "SELECT COUNT(*) FROM dbo.Inventories")) }

# Later stages (8D+) on top, so the current API build runs against its schema.
foreach ($s in Get-ChildItem (Join-Path $root 'DB_SCRIPTS') -Filter 'Phase8*_Tenant_Up.sql' | Where-Object { $_.Name -gt 'Phase8C_Tenant_Up.sql' } | Sort-Object Name) {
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
New-TestUser 'super' 'superadmin.c@platform.local' 0 ''
New-TestUser 'company' 'admin.c@pcstore.local' 1 'Admin'
New-TestUser 'company' 'manager.c@pcstore.local' 1 'Manager'
New-TestUser 'company' 'staff.c@pcstore.local' 1 'Staff'
New-TestUser 'company' 'admin2.c@testco2.local' $c2 'Admin'

# ---------- API ----------
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$api = Start-Process -FilePath 'dotnet' -ArgumentList "`"$apiDll`"" -WorkingDirectory $ApiBin -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $env:TEMP 'stageC_api_out.log') -RedirectStandardError (Join-Path $env:TEMP 'stageC_api_err.log')
Add-Type -AssemblyName System.Net.Http
[System.Net.ServicePointManager]::DefaultConnectionLimit = 64
$http = New-Object System.Net.Http.HttpClient
$http.BaseAddress = [Uri]"http://localhost:$Port/"
$http.Timeout = [TimeSpan]::FromSeconds(60)
try {
    $up = $false
    for ($i = 0; $i -lt 60 -and -not $up; $i++) { try { $up = $http.GetAsync('').Result.IsSuccessStatusCode } catch { Start-Sleep -Milliseconds 500 } }
    if (-not $up) { throw "API did not start. See $env:TEMP\stageC_api_err.log" }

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
    function OrderJson([int]$customer, [int]$branch, [object[]]$lines, [string]$key) {
        $items = ($lines | ForEach-Object { "{`"productId`":$($_[0]),`"quantity`":$($_[1])}" }) -join ','
        $b = if ($branch -gt 0) { ",`"branchId`":$branch" } else { '' }
        return "{`"customerId`":$customer$b,`"items`":[$items],`"clientRequestId`":`"$key`"}"
    }
    function TransferJson([int]$from, [int]$to, [object[]]$lines, [string]$key) {
        $items = ($lines | ForEach-Object { "{`"productId`":$($_[0]),`"quantity`":$($_[1])}" }) -join ','
        return "{`"fromBranchId`":$from,`"toBranchId`":$to,`"items`":[$items],`"notes`":`"Stage C test`",`"clientRequestId`":`"$key`"}"
    }
    function BStock([int]$branch, [int]$product) { return [decimal](Scalar "SELECT ISNULL((SELECT Quantity FROM dbo.BranchInventories WHERE BranchId=$branch AND ProductId=$product AND Bucket='Available'), 0)") }
    function CStock([int]$product) { return [decimal](Scalar "SELECT ISNULL((SELECT QuantityOnHand FROM dbo.Inventories WHERE ProductId=$product), -1)") }
    function K { return [guid]::NewGuid().ToString() }

    $adm = Login 'admin.c@pcstore.local'; $mgr = Login 'manager.c@pcstore.local'; $staff = Login 'staff.c@pcstore.local'
    $sa = Login 'superadmin.c@platform.local'; $adm2 = Login 'admin2.c@testco2.local'
    Assert-True 'S0 test accounts log in' ($adm -and $mgr -and $staff -and $sa -and $adm2)
    $cust = [int](Scalar "SELECT MIN(CustomerId) FROM dbo.Customers")

    # ---------- Branch management ----------
    $r = Send 'POST' 'tenant/1/branches' $adm '{"branchCode":"dvo-02","branchName":"Davao Downtown","address":"Downtown, Davao City"}'
    Assert-True 'B1 Admin creates branch (code normalised to DVO-02)' ($r.Status -eq 200 -and $r.Json.branchCode -eq 'DVO-02') "$($r.Status) $($r.Body)"
    $dvo = [int]$r.Json.branchId
    Assert-True 'B1b new branch gets the next ID' ($dvo -gt 1 -and $dvo -eq [int](Scalar "SELECT MAX(BranchId) FROM dbo.Branches")) "id=$dvo"
    Assert-True 'B2 duplicate code -> 409' ((Send 'POST' 'tenant/1/branches' $adm '{"branchCode":"DVO-02","branchName":"Again"}').Status -eq 409)
    Assert-True 'B2b invalid code -> 400' ((Send 'POST' 'tenant/1/branches' $adm '{"branchCode":"x","branchName":"Bad"}').Status -eq 400)
    Assert-True 'B2c missing name -> 400' ((Send 'POST' 'tenant/1/branches' $adm '{"branchCode":"OK-1","branchName":" "}').Status -eq 400)
    Assert-True 'B3 Manager cannot create branches (403)' ((Send 'POST' 'tenant/1/branches' $mgr '{"branchCode":"MGR-1","branchName":"No"}').Status -eq 403)
    Assert-True 'B3b Staff cannot create branches (403)' ((Send 'POST' 'tenant/1/branches' $staff '{"branchCode":"STF-1","branchName":"No"}').Status -eq 403)
    $list = Send 'GET' 'tenant/1/branches' $staff $null
    Assert-True 'B3c Staff can list branches (all of them)' ($list.Status -eq 200 -and @($list.Json).Count -eq [int](Scalar "SELECT COUNT(*) FROM dbo.Branches"))
    $r = Send 'PUT' "tenant/1/branches/$dvo" $adm '{"branchCode":"DVO-02","branchName":"Davao Downtown Branch","address":"C.M. Recto St, Davao City"}'
    Assert-True 'B4 Admin updates branch' ($r.Status -eq 200 -and (Scalar "SELECT BranchName FROM dbo.Branches WHERE BranchId=$dvo") -eq 'Davao Downtown Branch')
    Assert-True 'B4b MAIN code cannot change (400)' ((Send 'PUT' 'tenant/1/branches/1' $adm '{"branchCode":"HQ","branchName":"Main"}').Status -eq 400)
    Assert-True 'B4c Manager cannot edit branches (403)' ((Send 'PUT' "tenant/1/branches/$dvo" $mgr '{"branchCode":"DVO-02","branchName":"X"}').Status -eq 403)
    $ceb = [int](Send 'POST' 'tenant/1/branches' $adm '{"branchCode":"CEB-03","branchName":"Cebu Branch"}').Json.branchId
    Assert-True 'B6 MAIN cannot be deactivated (400)' ((Send 'POST' 'tenant/1/branches/1/deactivate' $adm $null).Status -eq 400)

    # Test products with 10 units at MAIN (Set Stock without branchId = MAIN, Stage B compatible).
    $prod = @{}
    foreach ($code in 'A','B','C','D','E','F','G','H') {
        $p = Send 'POST' 'tenant/1/products' $mgr "{`"productCode`":`"STAGEC-$code`",`"productName`":`"Stage C test $code`",`"unitPrice`":50,`"isActive`":true}"
        if ($p.Status -ne 200) { throw "product $code failed: $($p.Body)" }
        $prod[$code] = [int]$p.Json.productId
        $s = Send 'PUT' "tenant/1/inventory/$($prod[$code])" $mgr '{"quantityOnHand":10,"reorderLevel":2}'
        if ($s.Status -ne 200) { throw "stock $code failed: $($s.Body)" }
    }
    Assert-True 'S0b Set Stock without branchId goes to MAIN' ((BStock 1 $prod['A']) -eq 10 -and (CStock $prod['A']) -eq 10)

    # ---------- Branch stock ----------
    $r = Send 'PUT' "tenant/1/inventory/$($prod['A'])?branchId=$dvo" $mgr '{"quantityOnHand":4,"reason":"Opening count DVO-02"}'
    Assert-True 'S1 Set Stock at DVO-02 = 4' ($r.Status -eq 200 -and (BStock $dvo $prod['A']) -eq 4) "$($r.Status) $($r.Body)"
    Assert-True 'S1b MAIN unaffected (10), company total 14, reorder level kept' ((BStock 1 $prod['A']) -eq 10 -and (CStock $prod['A']) -eq 14 -and (Scalar "SELECT ReorderLevel FROM dbo.Inventories WHERE ProductId=$($prod['A'])") -eq '2.00')
    Assert-True 'S1c ledger: Adjustment +4 at DVO-02 (0->4)' ((Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE ProductId=$($prod['A']) AND BranchId=$dvo AND MovementType='Adjustment' AND QuantityChange=4 AND QuantityBefore=0 AND QuantityAfter=4") -eq '1')
    Assert-True 'S2 Staff cannot set stock (403)' ((Send 'PUT' "tenant/1/inventory/$($prod['A'])?branchId=$dvo" $staff '{"quantityOnHand":99}').Status -eq 403)
    $bi = Send 'GET' "tenant/1/branches/$dvo/inventory" $staff $null
    Assert-True 'S3 Staff can view branch stock (DVO-02 shows A=4)' ($bi.Status -eq 200 -and (@($bi.Json | Where-Object { $_.productId -eq $prod['A'] })[0].quantityOnHand -eq 4))

    # ---------- Sales at a branch ----------
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust $dvo @(,@($prod['A'], 3)) (K))
    Assert-True 'O1 sell 3 at DVO-02 -> 200, branch remaining 1' ($r.Status -eq 200 -and $r.Json.items[0].remainingStock -eq 1 -and $r.Json.branchId -eq $dvo) "$($r.Status) $($r.Body)"
    Assert-True 'O1b only DVO-02 deducted: DVO 1, MAIN 10, company 11' ((BStock $dvo $prod['A']) -eq 1 -and (BStock 1 $prod['A']) -eq 10 -and (CStock $prod['A']) -eq 11)
    $oid = $r.Json.orderId
    Assert-True 'O1c order and Sale movement carry the branch' ((Scalar "SELECT BranchId FROM dbo.Orders WHERE OrderId=$oid") -eq "$dvo" -and (Scalar "SELECT CONCAT(BranchId,'|',QuantityChange,'|',QuantityBefore,'|',QuantityAfter) FROM dbo.StockMovements WHERE OrderId=$oid") -eq "$dvo|-3.00|4.00|1.00")
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust $dvo @(,@($prod['A'], 5)) (K))
    Assert-True 'O2 sell 5 at DVO-02 (has 1) -> 409 although company has 11' ($r.Status -eq 409 -and $r.Json.message -eq 'Insufficient Stock. Available: 1. Requested: 5.' -and $r.Json.items[0].branchCode -eq 'DVO-02') "$($r.Status) $($r.Json.message)"
    Assert-True 'O2b nothing deducted' ((BStock $dvo $prod['A']) -eq 1 -and (CStock $prod['A']) -eq 11)
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust 0 @(,@($prod['A'], 2)) (K))
    Assert-True 'O3 order without branchId sells from MAIN (Stage B compatible)' ($r.Status -eq 200 -and (BStock 1 $prod['A']) -eq 8 -and (BStock $dvo $prod['A']) -eq 1)
    Assert-True 'O4 unknown branch -> 400 BranchNotFound' ((Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust 9999 @(,@($prod['A'], 1)) (K))).Json.error -eq 'BranchNotFound')
    Send 'PUT' "tenant/1/inventory/$($prod['B'])?branchId=$dvo" $mgr '{"quantityOnHand":5}' | Out-Null
    $par = Send-Parallel (1..10 | ForEach-Object { New-Req 'POST' 'tenant/1/orders' $staff (OrderJson $cust $dvo @(,@($prod['B'], 1)) (K)) })
    $ok = @($par | Where-Object Status -eq 200).Count; $cf = @($par | Where-Object Status -eq 409).Count
    Assert-True 'O5 10 concurrent sales x1 at DVO-02 (stock 5) -> exactly 5 succeed' ($ok -eq 5 -and $cf -eq 5) "200=$ok 409=$cf"
    Assert-True 'O5b DVO-02 B = 0, MAIN B untouched (10), company 10' ((BStock $dvo $prod['B']) -eq 0 -and (BStock 1 $prod['B']) -eq 10 -and (CStock $prod['B']) -eq 10)
    $key = K
    $r1 = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust 1 @(,@($prod['G'], 2)) $key)
    $r2 = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust 1 @(,@($prod['G'], 2)) $key)
    Assert-True 'O6 duplicate sale key -> one order, deducted once' ($r2.Json.duplicate -eq $true -and $r2.Json.orderId -eq $r1.Json.orderId -and (BStock 1 $prod['G']) -eq 8)

    # ---------- Sales screen product list (?availableOnly=true) ----------
    $mainList = Send 'GET' 'tenant/1/branches/1/inventory?availableOnly=true' $staff $null
    $mainExpected = [int](Scalar "SELECT COUNT(*) FROM dbo.BranchInventories b JOIN dbo.Products p ON p.ProductId=b.ProductId WHERE b.BranchId=1 AND b.Bucket='Available' AND b.Quantity>0 AND p.IsActive=1")
    $mainItems = @($mainList.Json)
    Assert-True 'U1 MAIN list = exactly MAIN''s in-stock active products' ($mainList.Status -eq 200 -and $mainItems.Count -eq $mainExpected -and @($mainItems | Where-Object { $_.quantityOnHand -le 0 -or -not $_.isActive }).Count -eq 0) "api=$($mainItems.Count) db=$mainExpected"
    Assert-True 'U1b list carries unitPrice and productId' (@($mainItems | Where-Object { $null -eq $_.unitPrice -or $_.productId -le 0 }).Count -eq 0)
    $dvoList = @((Send 'GET' "tenant/1/branches/$dvo/inventory?availableOnly=true" $staff $null).Json)
    $dvoIds = @($dvoList | ForEach-Object { $_.productId })
    Assert-True 'U2 DVO-02 list = only DVO-02 in-stock products (A=1 shown, sold-out B hidden)' ($dvoIds -contains $prod['A'] -and $dvoIds -notcontains $prod['B'] -and @($dvoList | Where-Object { $_.productId -eq $prod['A'] })[0].quantityOnHand -eq 1) "ids=$($dvoIds -join ',')"
    Assert-True 'U2b products stocked only at MAIN are not listed for DVO-02' ($dvoIds -notcontains $prod['H'])
    $allDvo = @((Send 'GET' "tenant/1/branches/$dvo/inventory" $staff $null).Json | ForEach-Object { $_.productId })
    Assert-True 'U3 without the flag the endpoint is unchanged (zero rows still listed)' ($allDvo -contains $prod['B'])
    Send 'PUT' "tenant/1/inventory/$($prod['H'])?branchId=$dvo" $mgr '{"quantityOnHand":2}' | Out-Null
    Send 'DELETE' "tenant/1/products/$($prod['H'])" $mgr $null | Out-Null
    $dvoIds2 = @((Send 'GET' "tenant/1/branches/$dvo/inventory?availableOnly=true" $staff $null).Json | ForEach-Object { $_.productId })
    Assert-True 'U4 archived product with stock is hidden' ($dvoIds2 -notcontains $prod['H'])
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust $dvo @(,@($prod['B'], 1)) (K))
    Assert-True 'U5 stale/hidden product submitted anyway -> API still rejects (409, Available: 0)' ($r.Status -eq 409 -and $r.Json.message -eq 'Insufficient Stock. Available: 0. Requested: 1.') "$($r.Status) $($r.Json.message)"
    $r = Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust $dvo @(,@($prod['H'], 1)) (K))
    Assert-True 'U5b archived product submitted anyway -> 400 ProductInactive' ($r.Status -eq 400 -and $r.Json.error -eq 'ProductInactive')
    Send 'PUT' "tenant/1/products/$($prod['H'])" $mgr "{`"productCode`":`"STAGEC-H`",`"productName`":`"Stage C test H`",`"unitPrice`":50,`"isActive`":true}" | Out-Null
    Send 'PUT' "tenant/1/inventory/$($prod['H'])?branchId=$dvo" $mgr '{"quantityOnHand":0}' | Out-Null
    $before = (@((Send 'GET' "tenant/1/branches/$dvo/inventory?availableOnly=true" $staff $null).Json | Where-Object { $_.productId -eq $prod['A'] }))[0].quantityOnHand
    Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust $dvo @(,@($prod['A'], 1)) (K)) | Out-Null
    $afterIds = @((Send 'GET' "tenant/1/branches/$dvo/inventory?availableOnly=true" $staff $null).Json | ForEach-Object { $_.productId })
    Assert-True 'U6 after selling the last unit the product drops off the branch list' ($before -eq 1 -and $afterIds -notcontains $prod['A'])
    Send 'PUT' "tenant/1/inventory/$($prod['A'])?branchId=$dvo" $mgr '{"quantityOnHand":1}' | Out-Null   # restore for later checks

    # ---------- Transfers ----------
    $r = Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['C'], 4)) (K))
    Assert-True 'T1 Manager transfers 4 C MAIN -> DVO-02' ($r.Status -eq 200 -and $r.Json.transferNumber -match '^TRF-\d{6}$') "$($r.Status) $($r.Body)"
    $tid = [int]$r.Json.stockTransferId
    Assert-True 'T1b MAIN 6, DVO-02 4, company total unchanged (10)' ((BStock 1 $prod['C']) -eq 6 -and (BStock $dvo $prod['C']) -eq 4 -and (CStock $prod['C']) -eq 10)
    $mv = Invoke-Sql $testTenant "SELECT CONCAT(MovementType,'|',BranchId,'|',QuantityChange,'|',QuantityBefore,'|',QuantityAfter) FROM dbo.StockMovements WHERE SourceType='StockTransferItem' AND SourceId=(SELECT StockTransferItemId FROM dbo.StockTransferItems WHERE StockTransferId=$tid) ORDER BY MovementType"
    Assert-True 'T1c ledger: TransferIn +4 (0->4) at DVO-02, TransferOut -4 (10->6) at MAIN' ((($mv | ForEach-Object { $_.Trim() }) -join ';') -eq "TransferIn|$dvo|4.00|0.00|4.00;TransferOut|1|-4.00|10.00|6.00") "$($mv -join ';')"
    Assert-True 'T1d both legs share one MovementGroupId' ((Scalar "SELECT COUNT(DISTINCT MovementGroupId) FROM dbo.StockMovements WHERE SourceType='StockTransferItem' AND SourceId=(SELECT StockTransferItemId FROM dbo.StockTransferItems WHERE StockTransferId=$tid)") -eq '1')
    Assert-True 'T1e transfer record: from, to, qty, date, user' ((Scalar "SELECT CONCAT(t.FromBranchId,'|',t.ToBranchId,'|',i.Quantity,'|',t.Status,'|',t.CreatedByName,'|',CASE WHEN t.CreatedAt IS NOT NULL AND t.CreatedByUserId IS NOT NULL THEN 'ok' END) FROM dbo.StockTransfers t JOIN dbo.StockTransferItems i ON i.StockTransferId=t.StockTransferId WHERE t.StockTransferId=$tid") -eq "1|$dvo|4|Completed|Test Manager|ok")
    $before = Scalar "SELECT COUNT(*) FROM dbo.StockTransfers"
    $r = Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['C'], 7)) (K))
    Assert-True 'T2 transfer 7 when MAIN has 6 -> 409 with exact message' ($r.Status -eq 409 -and $r.Json.message -eq 'Insufficient Stock. Available: 6. Requested: 7.') "$($r.Status) $($r.Json.message)"
    Assert-True 'T2b nothing moved, no transfer row' ((BStock 1 $prod['C']) -eq 6 -and (BStock $dvo $prod['C']) -eq 4 -and (Scalar "SELECT COUNT(*) FROM dbo.StockTransfers") -eq $before)
    Assert-True 'T3 same branch -> 400' ((Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 1 @(,@($prod['C'], 1)) (K))).Json.error -eq 'SameBranch')
    Assert-True 'T4 Staff cannot transfer (403)' ((Send 'POST' 'tenant/1/stock-transfers' $staff (TransferJson 1 $dvo @(,@($prod['C'], 1)) (K))).Status -eq 403)
    Assert-True 'T4b Staff cannot view transfers (403); Manager can' ((Send 'GET' 'tenant/1/stock-transfers' $staff $null).Status -eq 403 -and (Send 'GET' 'tenant/1/stock-transfers' $mgr $null).Status -eq 200)
    Assert-True 'T5 zero / negative quantity -> 400' ((Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['C'], 0)) (K))).Status -eq 400 -and (Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['C'], -3)) (K))).Status -eq 400)
    $key = K
    $t1 = Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['C'], 1)) $key)
    $t2 = Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['C'], 1)) $key)
    Assert-True 'T6 duplicate transfer key -> same transfer, moved once' ($t2.Json.duplicate -eq $true -and $t2.Json.stockTransferId -eq $t1.Json.stockTransferId -and (BStock 1 $prod['C']) -eq 5 -and (BStock $dvo $prod['C']) -eq 5)
    $par = Send-Parallel (1..8 | ForEach-Object { New-Req 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['D'], 2)) (K)) })
    $ok = @($par | Where-Object Status -eq 200).Count; $cf = @($par | Where-Object Status -eq 409).Count
    Assert-True 'T7 8 concurrent transfers x2 (MAIN has 10) -> exactly 5 succeed' ($ok -eq 5 -and $cf -eq 3) "200=$ok 409=$cf other=$((@($par | Where-Object { $_.Status -notin 200,409 }) | ForEach-Object Status) -join ',')"
    Assert-True 'T7b MAIN D = 0, DVO-02 D = 10' ((BStock 1 $prod['D']) -eq 0 -and (BStock $dvo $prod['D']) -eq 10)
    Send 'PUT' "tenant/1/inventory/$($prod['E'])?branchId=$dvo" $mgr '{"quantityOnHand":10}' | Out-Null
    $reqs = @(1..5 | ForEach-Object { New-Req 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(,@($prod['E'], 1)) (K)) }) +
            @(1..5 | ForEach-Object { New-Req 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson $dvo 1 @(,@($prod['E'], 1)) (K)) })
    $par = Send-Parallel $reqs
    Assert-True 'T8 10 concurrent opposite-direction transfers -> all succeed, no deadlock failures' (@($par | Where-Object Status -eq 200).Count -eq 10) (($par | ForEach-Object Status) -join ',')
    Assert-True 'T8b E: MAIN + DVO-02 = 20 and company total 20' (((BStock 1 $prod['E']) + (BStock $dvo $prod['E'])) -eq 20 -and (CStock $prod['E']) -eq 20)
    Send 'PUT' "tenant/1/inventory/$($prod['F'])?branchId=$dvo" $mgr '{"quantityOnHand":3}' | Out-Null
    $reqs = @(1..3 | ForEach-Object { New-Req 'POST' 'tenant/1/orders' $staff (OrderJson $cust $dvo @(,@($prod['F'], 1)) (K)) }) +
            @(1..3 | ForEach-Object { New-Req 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson $dvo 1 @(,@($prod['F'], 1)) (K)) })
    $par = Send-Parallel $reqs
    Assert-True 'T9 3 sales + 3 transfers racing for 3 units at DVO-02 -> exactly 3 succeed' (@($par | Where-Object Status -eq 200).Count -eq 3 -and @($par | Where-Object Status -eq 409).Count -eq 3) (($par | ForEach-Object Status) -join ',')
    Assert-True 'T9b DVO-02 F = 0, never negative' ((BStock $dvo $prod['F']) -eq 0)
    $r = Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $dvo @(@($prod['G'], 1), @($prod['H'], 50)) (K))
    Assert-True 'T11 multi-item transfer with one shortage -> 409, nothing moved' ($r.Status -eq 409 -and (BStock 1 $prod['G']) -eq 8 -and (BStock $dvo $prod['G']) -eq 0 -and (BStock 1 $prod['H']) -eq 10)

    # ---------- Deactivation ----------
    $r = Send 'POST' "tenant/1/branches/$dvo/deactivate" $adm $null
    Assert-True 'D1 deactivating a branch that holds stock -> 409' ($r.Status -eq 409 -and $r.Json.error -eq 'BranchHasStock') "$($r.Status) $($r.Body)"
    Assert-True 'D1b Manager cannot deactivate (403)' ((Send 'POST' "tenant/1/branches/$ceb/deactivate" $mgr $null).Status -eq 403)
    $r = Send 'POST' "tenant/1/branches/$ceb/deactivate" $adm $null
    Assert-True 'D2 empty branch CEB-03 deactivated' ($r.Status -eq 200 -and (Scalar "SELECT CAST(IsActive AS int) FROM dbo.Branches WHERE BranchId=$ceb") -eq '0')
    Assert-True 'D2b sale at inactive branch -> 400 BranchInactive' ((Send 'POST' 'tenant/1/orders' $staff (OrderJson $cust $ceb @(,@($prod['H'], 1)) (K))).Json.error -eq 'BranchInactive')
    Assert-True 'T10 transfer to inactive branch -> 400' ((Send 'POST' 'tenant/1/stock-transfers' $mgr (TransferJson 1 $ceb @(,@($prod['H'], 1)) (K))).Json.error -eq 'BranchInactive')
    Assert-True 'D2c Set Stock at inactive branch -> 400' ((Send 'PUT' "tenant/1/inventory/$($prod['H'])?branchId=$ceb" $mgr '{"quantityOnHand":1}').Status -eq 400)
    Assert-True 'D2d reactivate CEB-03' ((Send 'POST' "tenant/1/branches/$ceb/activate" $adm $null).Status -eq 200 -and (Scalar "SELECT CAST(IsActive AS int) FROM dbo.Branches WHERE BranchId=$ceb") -eq '1')

    # ---------- Security ----------
    Assert-True 'X1 Super Admin cannot read tenant branches (403)' ((Send 'GET' 'tenant/1/branches' $sa $null).Status -eq 403)
    Assert-True 'X2 other company Admin cannot read Company 1 branches or transfer (403)' ((Send 'GET' 'tenant/1/branches' $adm2 $null).Status -eq 403 -and (Send 'POST' 'tenant/1/stock-transfers' $adm2 (TransferJson 1 $dvo @(,@($prod['H'], 1)) (K))).Status -eq 403)
    Assert-True 'X3 anonymous -> 401' ((Send 'GET' 'tenant/1/branches' $null $null).Status -eq 401)
    Assert-True 'X4 movement history filter by branch works' ((Send 'GET' "tenant/1/stock-movements?branchId=$dvo&productId=$($prod['A'])" $mgr $null).Status -eq 200)

    # ---------- Global invariants ----------
    Assert-True 'G1 every branch balance = sum of its ledger rows' ((Scalar $branchRecon) -eq '0' -and (Scalar $ledgerNoBalance) -eq '0')
    Assert-True 'G2 company total = sum of branch Available, per product' ((Scalar $companyRecon) -eq '0')
    Assert-True 'G3 Stage B invariant still holds (Inventories = ledger Available)' ((Scalar $stageBRecon) -eq '0')
    Assert-True 'G4 no negative stock anywhere' ((Scalar "SELECT (SELECT COUNT(*) FROM dbo.Inventories WHERE QuantityOnHand<0) + (SELECT COUNT(*) FROM dbo.BranchInventories WHERE Quantity<0)") -eq '0')
    Assert-True 'G5 historical orders unchanged' ($ordBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, Status, ClientRequestId))) FROM dbo.Orders WHERE OrderId <= $maxOrderBefore") -and $itemBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))) FROM dbo.OrderItems WHERE OrderId <= $maxOrderBefore"))
    Assert-True 'G6 pre-Stage-C ledger rows unchanged' ($ledgerBefore -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(StockMovementId, ProductId, MovementType, QuantityChange, QuantityBefore, QuantityAfter, OrderId, SourceId))) FROM dbo.StockMovements WHERE StockMovementId <= $maxMoveBefore"))
    $ErrorActionPreference = 'Continue'
    $neg = & sqlcmd -S $Server -E -I -b -d $testTenant -Q "UPDATE dbo.BranchInventories SET Quantity = -1 WHERE BranchId = $dvo AND ProductId = $($prod['D'])" 2>&1 | Out-String
    Assert-True 'G7 database rejects negative branch stock (CHECK)' ($LASTEXITCODE -ne 0 -and $neg -match 'CK_BranchInventories_Quantity_NonNegative')
    $ErrorActionPreference = 'Stop'
    Assert-True 'G8 no server errors (500) logged' (-not (Select-String -Path (Join-Path $env:TEMP 'stageC_api_out.log') -Pattern 'An unhandled exception' -Quiet))
}
finally {
    if ($api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force }
    Remove-Item Env:\ConnectionStrings__MasterCrm -ErrorAction SilentlyContinue
    Remove-Item Env:\ASPNETCORE_URLS -ErrorAction SilentlyContinue
    $http.Dispose()
}

$results | Format-Table -AutoSize | Out-String -Width 220
$failed = @($results | Where-Object Result -eq 'FAIL').Count
"TOTAL: $($results.Count)  PASSED: $($results.Count - $failed)  FAILED: $failed"
if ($failed -gt 0) { exit 1 }
