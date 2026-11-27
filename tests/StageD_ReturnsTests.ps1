<#
 PC STORE CRM - PHASE 8 STAGE D RETURNS / REJECTIONS TESTS (ISOLATED TEST DATABASES ONLY)

 Restores the given backups as PCStoreCRM_Master_StageDTest / PCStoreCRM_Tenant1_StageDTest, applies the reviewed
 Phase 8 scripts, provisions random-password accounts, starts the API on http://localhost:5296 against the TEST
 copies and checks cancellations, returns, rejections, inspections and dispositions end to end.
 Refuses to touch any database not named *_StageDTest.

 Usage:
   powershell -ExecutionPolicy Bypass -File tests\StageD_ReturnsTests.ps1 -BackupDir "<folder with the two .bak files>" [-ApiBin <api build>] [-DataDir <folder>]
#>
param(
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [string]$Server = "(localdb)\MSSQLLocalDB",
    [int]$Port = 5296,
    [string]$ApiBin = '',
    [string]$DataDir = 'C:\PCStoreCRM_Backups\TestDBs'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $ApiBin) { $ApiBin = Join-Path $root 'Printcconnect.api\bin\Debug\net10.0' }
$apiDll = Join-Path $ApiBin 'Printcconnect.api.dll'
$testMaster = 'PCStoreCRM_Master_StageDTest'
$testTenant = 'PCStoreCRM_Tenant1_StageDTest'
if (-not (Test-Path $apiDll)) { throw "API build not found: $apiDll" }

function Invoke-Sql([string]$db, [string]$query) {
    $ErrorActionPreference = 'Continue'
    if ($db -notlike '*_StageDTest' -and $db -ne 'master') { throw "Refusing to run against non-test database '$db'." }
    $out = & sqlcmd -S $Server -E -I -b -W -h -1 -d $db -Q "SET NOCOUNT ON; $query" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "SQL failed on ${db}: $out" }
    return $out
}
function Scalar([string]$query) { return ((Invoke-Sql $testTenant $query) | Select-Object -First 1).ToString().Trim() }
function Apply([string]$db, [string]$script) {
    & sqlcmd -S $Server -E -I -b -d $db -i (Join-Path $root "DB_SCRIPTS\$script") | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$script failed on $db" }
}

# ---------- isolated databases ----------
New-Item -ItemType Directory -Force $DataDir | Out-Null
foreach ($pair in @(@($testMaster, 'PCStoreCRM_Master'), @($testTenant, 'PCStoreCRM_Tenant1'))) {
    $name = $pair[0]; $logical = $pair[1]
    Invoke-Sql 'master' "IF DB_ID('$name') IS NOT NULL BEGIN ALTER DATABASE [$name] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$name]; END" | Out-Null
    Invoke-Sql 'master' "RESTORE DATABASE [$name] FROM DISK=N'$BackupDir\$logical.bak' WITH MOVE N'$logical' TO N'$DataDir\$name.mdf', MOVE N'${logical}_log' TO N'$DataDir\${name}_log.ldf', CHECKSUM, REPLACE" | Out-Null
}
Invoke-Sql $testMaster @"
UPDATE dbo.CompanyDatabases SET DatabaseName = N'$testTenant' WHERE CompanyId = 1;
INSERT dbo.Companies (CompanyCode, CompanyName, IsActive, CreatedAt) VALUES ('TESTCO2', 'Test Company Two', 1, SYSUTCDATETIME());
INSERT dbo.CompanyDatabases (CompanyId, ServerName, DatabaseName, CredentialKey, IsActive)
SELECT CompanyId, N'$Server', N'$testTenant', N'TestCo2', 1 FROM dbo.Companies WHERE CompanyCode = 'TESTCO2';
"@ | Out-Null
$c2 = [int]((Invoke-Sql $testMaster "SELECT CompanyId FROM dbo.Companies WHERE CompanyCode='TESTCO2'") | Select-Object -First 1).Trim()
Apply $testMaster 'Phase8A_Master_Up.sql'
Apply $testTenant 'Phase8B_Tenant_Up.sql'
Apply $testTenant 'Phase8C_Tenant_Up.sql'

# ---------- baseline before Stage D ----------
$sig = @{
    Orders      = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, Status, ClientRequestId, BranchId))) FROM dbo.Orders"
    OrdersNoSt  = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, ClientRequestId, BranchId))) FROM dbo.Orders"
    OrderItems  = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))) FROM dbo.OrderItems"
    Inventories = "SELECT CONCAT(COUNT(*), ':', ISNULL(SUM(QuantityOnHand),0), ':', CHECKSUM_AGG(BINARY_CHECKSUM(InventoryId, ProductId, QuantityOnHand, ReorderLevel, LastUpdatedAt))) FROM dbo.Inventories"
    Branch      = "SELECT CONCAT(COUNT(*), ':', ISNULL(SUM(Quantity),0), ':', CHECKSUM_AGG(BINARY_CHECKSUM(BranchInventoryId, BranchId, ProductId, Bucket, Quantity))) FROM dbo.BranchInventories"
    Ledger      = "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(StockMovementId, ProductId, BranchId, Bucket, MovementType, QuantityChange, QuantityBefore, QuantityAfter, OrderId, SourceId))) FROM dbo.StockMovements"
}
$before = @{}; foreach ($k in $sig.Keys) { $before[$k] = Scalar $sig[$k] }
$maxOrderBefore = [int](Scalar "SELECT ISNULL(MAX(OrderId),0) FROM dbo.Orders")
$maxMoveBefore = [long](Scalar "SELECT ISNULL(MAX(StockMovementId),0) FROM dbo.StockMovements")

Apply $testTenant 'Phase8D_Tenant_Up.sql'
# Any later stages on top (none yet).
foreach ($s in Get-ChildItem (Join-Path $root 'DB_SCRIPTS') -Filter 'Phase8*_Tenant_Up.sql' | Where-Object { $_.Name -gt 'Phase8D_Tenant_Up.sql' } | Sort-Object Name) { Apply $testTenant $s.Name }

$results = New-Object System.Collections.Generic.List[object]
function Assert-True([string]$name, [bool]$cond, [string]$detail = '') {
    $results.Add([pscustomobject]@{ Result = $(if ($cond) { 'PASS' } else { 'FAIL' }); Test = $name; Detail = $detail })
}
foreach ($k in 'Orders','OrderItems','Inventories','Branch','Ledger') {
    Assert-True "M1 $k unchanged by the Phase8D migration" ($before[$k] -eq (Scalar $sig[$k])) $before[$k]
}
Assert-True 'M2 six new tables created, empty' ((Scalar "SELECT CONCAT((SELECT COUNT(*) FROM sys.tables WHERE name IN ('SalesReturns','SalesReturnItems','ReturnInspections','ReturnDispositions','OrderItemReturnBalances','OrderStatusHistory')), ':', (SELECT COUNT(*) FROM dbo.SalesReturns)+(SELECT COUNT(*) FROM dbo.OrderStatusHistory))") -eq '6:0')
Apply $testTenant 'Phase8D_Tenant_Up.sql'
Assert-True 'M3 Phase8D script is idempotent' ((Scalar "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE '%Phase8D%'") -eq '1')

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
New-TestUser 'super' 'superadmin.d@platform.local' 0 ''
New-TestUser 'company' 'admin.d@pcstore.local' 1 'Admin'
New-TestUser 'company' 'manager.d@pcstore.local' 1 'Manager'
New-TestUser 'company' 'staff.d@pcstore.local' 1 'Staff'
New-TestUser 'company' 'admin2.d@testco2.local' $c2 'Admin'

# ---------- API ----------
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$apiLog = Join-Path $env:TEMP 'stageD_api_out.log'
$api = Start-Process -FilePath 'dotnet' -ArgumentList "`"$apiDll`"" -WorkingDirectory $ApiBin -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput $apiLog -RedirectStandardError (Join-Path $env:TEMP 'stageD_api_err.log')
Add-Type -AssemblyName System.Net.Http
[System.Net.ServicePointManager]::DefaultConnectionLimit = 64
$http = New-Object System.Net.Http.HttpClient
$http.BaseAddress = [Uri]"http://localhost:$Port/"
$http.Timeout = [TimeSpan]::FromSeconds(60)
try {
    $up = $false
    for ($i = 0; $i -lt 60 -and -not $up; $i++) { try { $up = $http.GetAsync('').Result.IsSuccessStatusCode } catch { Start-Sleep -Milliseconds 500 } }
    if (-not $up) { throw "API did not start. See $env:TEMP\stageD_api_err.log" }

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
    function K { return [guid]::NewGuid().ToString() }
    function Stock([int]$branch, [int]$product, [string]$bucket = 'Available') {
        return [decimal](Scalar "SELECT ISNULL((SELECT Quantity FROM dbo.BranchInventories WHERE BranchId=$branch AND ProductId=$product AND Bucket='$bucket'), 0)")
    }
    function Company([int]$product) { return [decimal](Scalar "SELECT ISNULL((SELECT QuantityOnHand FROM dbo.Inventories WHERE ProductId=$product), 0)") }

    $adm = Login 'admin.d@pcstore.local'; $mgr = Login 'manager.d@pcstore.local'; $staff = Login 'staff.d@pcstore.local'
    $sa = Login 'superadmin.d@platform.local'; $adm2 = Login 'admin2.d@testco2.local'
    Assert-True 'S0 test accounts log in' ($adm -and $mgr -and $staff -and $sa -and $adm2)
    $cust = [int](Scalar "SELECT MIN(CustomerId) FROM dbo.Customers")
    $dvo = [int](Send 'POST' 'tenant/1/branches' $adm '{"branchCode":"DVO-D","branchName":"Davao Returns Test"}').Json.branchId

    $prod = @{}
    foreach ($code in 'A','B','C','D','E','F','G','H') {
        $p = Send 'POST' 'tenant/1/products' $mgr "{`"productCode`":`"STAGED-$code`",`"productName`":`"Stage D test $code`",`"unitPrice`":100,`"isActive`":true}"
        if ($p.Status -ne 200) { throw "product $code failed: $($p.Body)" }
        $prod[$code] = [int]$p.Json.productId
        if ((Send 'PUT' "tenant/1/inventory/$($prod[$code])" $mgr '{"quantityOnHand":10,"reorderLevel":1}').Status -ne 200) { throw "stock $code failed" }
    }
    function Sell([int]$product, [int]$qty, [int]$branch = 1) {
        $r = Send 'POST' 'tenant/1/orders' $staff "{`"customerId`":$cust,`"branchId`":$branch,`"items`":[{`"productId`":$product,`"quantity`":$qty}],`"clientRequestId`":`"$(K)`"}"
        if ($r.Status -ne 200) { throw "sale failed: $($r.Body)" }
        return [int]$r.Json.orderId
    }
    function Line([int]$orderId) { return [int](Scalar "SELECT MIN(OrderItemId) FROM dbo.OrderItems WHERE OrderId=$orderId") }
    function ReturnJson([int]$orderId, [int]$line, [int]$qty, [string]$key, [string]$type = 'CustomerReturn') {
        return "{`"orderId`":$orderId,`"returnType`":`"$type`",`"reason`":`"Stage D test`",`"items`":[{`"orderItemId`":$line,`"quantity`":$qty}],`"clientRequestId`":`"$key`"}"
    }
    function Insp([int]$returnId) { return ,@(Invoke-Sql $testTenant "SELECT CONCAT(i.ReturnInspectionId,'|',i.Condition,'|',i.Quantity) FROM dbo.ReturnInspections i JOIN dbo.SalesReturnItems ri ON ri.SalesReturnItemId=i.SalesReturnItemId WHERE ri.SalesReturnId=$returnId ORDER BY i.ReturnInspectionId" | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
    function ItemId([int]$returnId) { return [int](Scalar "SELECT MIN(SalesReturnItemId) FROM dbo.SalesReturnItems WHERE SalesReturnId=$returnId") }
    function RStatus([int]$returnId) { return Scalar "SELECT Status FROM dbo.SalesReturns WHERE SalesReturnId=$returnId" }

    # ---------- 1. Working product: returned, received, inspected, restocked ONCE ----------
    $o1 = Sell $prod['A'] 3
    Assert-True 'R0 customer return refused before delivery (Paid order)' ((Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o1 (Line $o1) 1 (K))).Json.error -eq 'InvalidStatus')
    Assert-True 'R0b Staff marks order Delivered' ((Send 'POST' "tenant/1/orders/$o1/deliver" $staff $null).Status -eq 200)
    $r = Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o1 (Line $o1) 2 (K))
    Assert-True 'R1 return requested (AwaitingReceipt)' ($r.Status -eq 200 -and $r.Json.data.status -eq 'AwaitingReceipt') "$($r.Status) $($r.Body)"
    $ret1 = [int]$r.Json.data.salesReturnId
    Assert-True 'R1b request alone changes no stock (Available 7, PendingInspection 0)' ((Stock 1 $prod['A']) -eq 7 -and (Stock 1 $prod['A'] 'PendingInspection') -eq 0 -and (Company $prod['A']) -eq 7)
    Assert-True 'R1c inspection before receipt refused' ((Send 'POST' "tenant/1/returns/$ret1/inspect" $staff "{`"items`":[{`"salesReturnItemId`":$(ItemId $ret1),`"resellableQuantity`":2,`"defectiveQuantity`":0}]}").Status -eq 409)
    $r = Send 'POST' "tenant/1/returns/$ret1/receive" $staff '{"receivingBranchId":1}'
    Assert-True 'R1d received -> PendingInspection 2, Available still 7 (not sellable yet)' ($r.Status -eq 200 -and (Stock 1 $prod['A'] 'PendingInspection') -eq 2 -and (Stock 1 $prod['A']) -eq 7 -and (Company $prod['A']) -eq 7) "$($r.Status) $($r.Body)"
    Assert-True 'R1e duplicate receive refused, nothing doubled' ((Send 'POST' "tenant/1/returns/$ret1/receive" $staff '{"receivingBranchId":1}').Status -eq 409 -and (Stock 1 $prod['A'] 'PendingInspection') -eq 2)
    $r = Send 'POST' "tenant/1/returns/$ret1/inspect" $staff "{`"items`":[{`"salesReturnItemId`":$(ItemId $ret1),`"resellableQuantity`":2,`"defectiveQuantity`":0,`"notes`":`"Sealed box`"}]}"
    Assert-True 'R1f inspected resellable (still PendingInspection until approved)' ($r.Status -eq 200 -and (RStatus $ret1) -eq 'Inspected' -and (Stock 1 $prod['A'] 'PendingInspection') -eq 2 -and (Stock 1 $prod['A']) -eq 7)
    Assert-True 'R1g duplicate inspection refused' ((Send 'POST' "tenant/1/returns/$ret1/inspect" $staff "{`"items`":[{`"salesReturnItemId`":$(ItemId $ret1),`"resellableQuantity`":2,`"defectiveQuantity`":0}]}").Status -eq 409)
    $i1 = [int]((Insp $ret1)[0].Split('|')[0])
    Assert-True 'R1h Staff cannot approve restock (403)' ((Send 'POST' "tenant/1/return-inspections/$i1/decide" $staff '{"action":"Restock"}').Status -eq 403)
    $r = Send 'POST' "tenant/1/return-inspections/$i1/decide" $mgr '{"action":"Restock"}'
    Assert-True 'R1i Manager restock -> Available 9, Pending 0, company 9, return Completed' ($r.Status -eq 200 -and (Stock 1 $prod['A']) -eq 9 -and (Stock 1 $prod['A'] 'PendingInspection') -eq 0 -and (Company $prod['A']) -eq 9 -and (RStatus $ret1) -eq 'Completed') "$($r.Status) $($r.Body)"
    $r = Send 'POST' "tenant/1/return-inspections/$i1/decide" $mgr '{"action":"Restock"}'
    Assert-True 'R1j second restock refused; stock not doubled' ($r.Status -eq 409 -and (Stock 1 $prod['A']) -eq 9 -and (Company $prod['A']) -eq 9)
    Assert-True 'R1k ledger: ReturnReceived +2 (PI), ReturnRestocked -2 (PI) / +2 (Available), each once' ((Scalar "SELECT CONCAT((SELECT COUNT(*) FROM dbo.StockMovements WHERE MovementType='ReturnReceived' AND ProductId=$($prod['A']) AND QuantityChange=2 AND Bucket='PendingInspection'), ':', (SELECT COUNT(*) FROM dbo.StockMovements WHERE MovementType='ReturnRestocked' AND ProductId=$($prod['A'])), ':', (SELECT SUM(QuantityChange) FROM dbo.StockMovements WHERE MovementType='ReturnRestocked' AND ProductId=$($prod['A']) AND Bucket='Available'))") -eq '1:2:2.00')
    Assert-True 'R1l decision logged (ReturnDispositions)' ((Scalar "SELECT COUNT(*) FROM dbo.ReturnDispositions WHERE ReturnInspectionId=$i1 AND Action='Restock' AND DecidedByName='Test Manager'") -eq '1')

    # ---------- 2/3. Defective -> quarantine; quarantine cannot be sold; write-off ----------
    $o2 = Sell $prod['B'] 2; Send 'POST' "tenant/1/orders/$o2/deliver" $staff $null | Out-Null
    $ret2 = [int](Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o2 (Line $o2) 2 (K))).Json.data.salesReturnId
    Send 'POST' "tenant/1/returns/$ret2/receive" $staff '{"receivingBranchId":1}' | Out-Null
    Send 'POST' "tenant/1/returns/$ret2/inspect" $staff "{`"items`":[{`"salesReturnItemId`":$(ItemId $ret2),`"resellableQuantity`":0,`"defectiveQuantity`":2,`"notes`":`"No display`"}]}" | Out-Null
    $i2 = [int]((Insp $ret2)[0].Split('|')[0])
    $r = Send 'POST' "tenant/1/return-inspections/$i2/decide" $mgr '{"action":"Restock"}'
    Assert-True 'R2 defective goods cannot be restocked (400 NotResellable)' ($r.Status -eq 400 -and $r.Json.error -eq 'NotResellable')
    $r = Send 'POST' "tenant/1/return-inspections/$i2/decide" $mgr '{"action":"Quarantine","reason":"Dead on arrival"}'
    Assert-True 'R2b quarantined: Quarantine 2, Available unchanged (8), company unchanged' ($r.Status -eq 200 -and (Stock 1 $prod['B'] 'Quarantine') -eq 2 -and (Stock 1 $prod['B']) -eq 8 -and (Company $prod['B']) -eq 8 -and (Stock 1 $prod['B'] 'PendingInspection') -eq 0)
    Sell $prod['B'] 8 | Out-Null
    $r = Send 'POST' 'tenant/1/orders' $staff "{`"customerId`":$cust,`"branchId`":1,`"items`":[{`"productId`":$($prod['B']),`"quantity`":1}],`"clientRequestId`":`"$(K)`"}"
    Assert-True 'R3 quarantined stock cannot be sold (Available 0, Quarantine 2 -> 409)' ($r.Status -eq 409 -and $r.Json.message -eq 'Insufficient Stock. Available: 0. Requested: 1.' -and (Stock 1 $prod['B'] 'Quarantine') -eq 2)
    $avail = @((Send 'GET' 'tenant/1/branches/1/inventory?availableOnly=true' $staff $null).Json | ForEach-Object { $_.productId })
    Assert-True 'R3b quarantined product not offered in the Sales product list' ($avail -notcontains $prod['B'])
    Assert-True 'R3c write-off without reason refused' ((Send 'POST' "tenant/1/return-inspections/$i2/decide" $mgr '{"action":"WriteOff"}').Json.error -eq 'ReasonRequired')
    $r = Send 'POST' "tenant/1/return-inspections/$i2/decide" $mgr '{"action":"WriteOff","reason":"Burnt board, not repairable"}'
    Assert-True 'R3d write-off removes from quarantine only; return Completed' ($r.Status -eq 200 -and (Stock 1 $prod['B'] 'Quarantine') -eq 0 -and (Company $prod['B']) -eq 0 -and (RStatus $ret2) -eq 'Completed')

    # Supplier return and repair dispositions (returns received at the other branch)
    $o3 = Sell $prod['C'] 3; Send 'POST' "tenant/1/orders/$o3/deliver" $staff $null | Out-Null
    $ret3 = [int](Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o3 (Line $o3) 3 (K))).Json.data.salesReturnId
    Send 'POST' "tenant/1/returns/$ret3/receive" $staff "{`"receivingBranchId`":$dvo}" | Out-Null
    Send 'POST' "tenant/1/returns/$ret3/inspect" $staff "{`"items`":[{`"salesReturnItemId`":$(ItemId $ret3),`"resellableQuantity`":1,`"defectiveQuantity`":2}]}" | Out-Null
    $ins3 = Insp $ret3
    Assert-True 'R4 split inspection: 1 resellable + 2 defective lines' ($ins3.Count -eq 2 -and $ins3[0] -like '*|Resellable|1' -and $ins3[1] -like '*|Defective|2') ($ins3 -join ';')
    $iRes = [int]$ins3[0].Split('|')[0]; $iDef = [int]$ins3[1].Split('|')[0]
    Assert-True 'R4b supplier return requires quarantine first (409)' ((Send 'POST' "tenant/1/return-inspections/$iDef/decide" $mgr '{"action":"SupplierReturn"}').Status -eq 409)
    Send 'POST' "tenant/1/return-inspections/$iDef/decide" $mgr '{"action":"Quarantine"}' | Out-Null
    $sup = [int](Scalar "SELECT MIN(SupplierId) FROM dbo.Suppliers")
    $r = Send 'POST' "tenant/1/return-inspections/$iDef/decide" $mgr "{`"action`":`"SupplierReturn`",`"supplierId`":$sup,`"reference`":`"RMA-7781`"}"
    Assert-True 'R4c supplier return from quarantine at DVO-D (Quarantine 2 -> 0)' ($r.Status -eq 200 -and (Stock $dvo $prod['C'] 'Quarantine') -eq 0 -and (Scalar "SELECT CONCAT(SupplierId,'|',Reference) FROM dbo.ReturnDispositions WHERE ReturnInspectionId=$iDef AND Action='SupplierReturn'") -eq "$sup|RMA-7781")
    Send 'POST' "tenant/1/return-inspections/$iRes/decide" $mgr '{"action":"Restock"}' | Out-Null
    Assert-True 'R8 return lands at the RECEIVING branch: DVO-D Available +1, MAIN unchanged (7)' ((Stock $dvo $prod['C']) -eq 1 -and (Stock 1 $prod['C']) -eq 7 -and (Company $prod['C']) -eq 8 -and (RStatus $ret3) -eq 'Completed')
    $o4 = Sell $prod['D'] 1; Send 'POST' "tenant/1/orders/$o4/deliver" $staff $null | Out-Null
    $ret4 = [int](Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o4 (Line $o4) 1 (K))).Json.data.salesReturnId
    Send 'POST' "tenant/1/returns/$ret4/receive" $staff "{`"receivingBranchId`":$dvo}" | Out-Null
    Send 'POST' "tenant/1/returns/$ret4/inspect" $staff "{`"items`":[{`"salesReturnItemId`":$(ItemId $ret4),`"resellableQuantity`":0,`"defectiveQuantity`":1}]}" | Out-Null
    $i4 = [int]((Insp $ret4)[0].Split('|')[0])
    Send 'POST' "tenant/1/return-inspections/$i4/decide" $mgr '{"action":"Quarantine"}' | Out-Null
    $r = Send 'POST' "tenant/1/return-inspections/$i4/decide" $mgr '{"action":"Repaired","reason":"Replaced fan"}'
    Assert-True 'R4d repaired: Quarantine -> Available at DVO-D (+1), company +1' ($r.Status -eq 200 -and (Stock $dvo $prod['D']) -eq 1 -and (Stock $dvo $prod['D'] 'Quarantine') -eq 0 -and (Company $prod['D']) -eq 10)

    # ---------- 4. Rejected delivery tracked until physically received ----------
    $o5 = Sell $prod['F'] 2
    Assert-True 'R5 dispatch -> OutForDelivery' ((Send 'POST' "tenant/1/orders/$o5/dispatch" $staff $null).Status -eq 200)
    Assert-True 'R5b out-for-delivery order cannot be cancelled' ((Send 'POST' "tenant/1/orders/$o5/cancel" $mgr '{"reason":"x"}').Json.error -eq 'InvalidStatus')
    $r = Send 'POST' 'tenant/1/returns' $staff "{`"orderId`":$o5,`"returnType`":`"DeliveryRejection`",`"reason`":`"Customer refused: wrong model`",`"clientRequestId`":`"$(K)`"}"
    $ret5 = [int]$r.Json.data.salesReturnId
    Assert-True 'R5c rejection recorded: order DeliveryRejected, return AwaitingReceipt, no stock change' ($r.Status -eq 200 -and (Scalar "SELECT Status FROM dbo.Orders WHERE OrderId=$o5") -eq 'DeliveryRejected' -and (RStatus $ret5) -eq 'AwaitingReceipt' -and (Stock 1 $prod['F']) -eq 8 -and (Stock $dvo $prod['F'] 'PendingInspection') -eq 0) "$($r.Status) $($r.Body)"
    $open = @((Send 'GET' 'tenant/1/returns?status=AwaitingReceipt' $staff $null).Json | ForEach-Object { $_.salesReturnId })
    Assert-True 'R5d open rejection listed as AwaitingReceipt' ($open -contains $ret5)
    Assert-True 'R5e a rejection cannot be withdrawn without receipt' ((Send 'POST' "tenant/1/returns/$ret5/cancel" $mgr '{"reason":"x"}').Json.error -eq 'RejectionCannotBeCancelled')
    Send 'POST' "tenant/1/returns/$ret5/receive" $staff "{`"receivingBranchId`":$dvo}" | Out-Null
    Assert-True 'R5f physically received at DVO-D -> PendingInspection 2 there' ((Stock $dvo $prod['F'] 'PendingInspection') -eq 2 -and (Stock 1 $prod['F'] 'PendingInspection') -eq 0 -and (RStatus $ret5) -eq 'Received')

    # ---------- 5. Quantity above sold / eligible ----------
    $o6 = Sell $prod['E'] 3; Send 'POST' "tenant/1/orders/$o6/deliver" $staff $null | Out-Null
    $r = Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o6 (Line $o6) 5 (K))
    Assert-True 'R6 return 5 of 3 sold -> 409 Eligible: 3. Requested: 5.' ($r.Status -eq 409 -and $r.Json.message -eq 'Return quantity exceeds the eligible sold quantity. Eligible: 3. Requested: 5.') "$($r.Status) $($r.Json.message)"
    Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o6 (Line $o6) 2 (K)) | Out-Null
    $r = Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o6 (Line $o6) 2 (K))
    Assert-True 'R6b after returning 2, another 2 -> 409 Eligible: 1' ($r.Status -eq 409 -and $r.Json.message -like '*Eligible: 1. Requested: 2.')
    Assert-True 'R6c zero quantity -> 400' ((Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o6 (Line $o6) 0 (K))).Status -eq 400)

    # ---------- 6. Duplicate submissions ----------
    $o7 = Sell $prod['G'] 5; Send 'POST' "tenant/1/orders/$o7/deliver" $staff $null | Out-Null
    $key = K
    $d1 = Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o7 (Line $o7) 1 $key)
    $d2 = Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o7 (Line $o7) 1 $key)
    Assert-True 'R7 duplicate return submission -> same return, claimed once' ($d2.Json.data.duplicate -eq $true -and $d2.Json.data.salesReturnId -eq $d1.Json.data.salesReturnId -and (Scalar "SELECT ReturnedQuantity FROM dbo.OrderItemReturnBalances WHERE OrderItemId=$(Line $o7)") -eq '1')

    # ---------- 7. Concurrency ----------
    $par = Send-Parallel (1..8 | ForEach-Object { New-Req 'POST' 'tenant/1/returns' $staff (ReturnJson $o7 (Line $o7) 1 (K)) })
    $ok = @($par | Where-Object Status -eq 200).Count; $cf = @($par | Where-Object Status -eq 409).Count
    Assert-True 'R8a 8 concurrent returns of 1 with 4 still eligible -> exactly 4 succeed' ($ok -eq 4 -and $cf -eq 4) "200=$ok 409=$cf other=$((@($par | Where-Object { $_.Status -notin 200,409 }) | ForEach-Object Status) -join ',')"
    Assert-True 'R8b claimed never exceeds sold (5 of 5)' ((Scalar "SELECT CONCAT(ReturnedQuantity,'/',EligibleQuantity) FROM dbo.OrderItemReturnBalances WHERE OrderItemId=$(Line $o7)") -eq '5/5')
    Send 'POST' "tenant/1/returns/$ret5/inspect" $staff "{`"items`":[{`"salesReturnItemId`":$(ItemId $ret5),`"resellableQuantity`":2,`"defectiveQuantity`":0}]}" | Out-Null
    $i5 = [int]((Insp $ret5)[0].Split('|')[0])
    $par = Send-Parallel (1..6 | ForEach-Object { New-Req 'POST' "tenant/1/return-inspections/$i5/decide" $mgr '{"action":"Restock"}' })
    Assert-True 'R8c 6 concurrent restock approvals -> exactly 1 succeeds' (@($par | Where-Object Status -eq 200).Count -eq 1 -and @($par | Where-Object Status -eq 409).Count -eq 5) (($par | ForEach-Object Status) -join ',')
    Assert-True 'R8d rejected goods restocked once at DVO-D (+2), MAIN unchanged (8)' ((Stock $dvo $prod['F']) -eq 2 -and (Stock 1 $prod['F']) -eq 8 -and (Company $prod['F']) -eq 10)

    # ---------- 9. Historical orders without a verified deduction (212 / 213) ----------
    $h = Send 'GET' 'tenant/1/orders/213/returnable' $staff $null
    Assert-True 'H1 order 213: stock not tracked, nothing eligible' ($h.Status -eq 200 -and $h.Json.data.stockTracked -eq $false -and $h.Json.data.lines[0].eligibleToReturn -eq 0 -and $h.Json.data.canCancel -eq $true) "$($h.Status)"
    $p254Main = Stock 1 254; $p254Company = Company 254
    $paidBefore = [decimal](Send 'GET' 'tenant/1/reports/overview' $adm $null).Json.paidSales
    Assert-True 'H2 Staff cannot cancel orders (403)' ((Send 'POST' 'tenant/1/orders/213/cancel' $staff '{"reason":"x"}').Status -eq 403)
    Assert-True 'H2b cancellation requires a reason' ((Send 'POST' 'tenant/1/orders/213/cancel' $mgr '{"reason":" "}').Json.error -eq 'ReasonRequired')
    $r = Send 'POST' 'tenant/1/orders/213/cancel' $mgr '{"reason":"Test order created before stock tracking; quantity 1000 was never available"}'
    Assert-True 'H3 order 213 cancelled with NO stock movement' ($r.Status -eq 200 -and $r.Json.data.releasedLines -eq 0 -and $r.Json.message -like '*No stock movement*') "$($r.Status) $($r.Body)"
    Assert-True 'H3b product 254 stock unchanged (no 1,000 units restored)' ((Stock 1 254) -eq $p254Main -and (Company 254) -eq $p254Company -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE OrderId IN (212,213)") -eq '0')
    Assert-True 'H3c order 213 data preserved (only status changed), history row recorded' ((Scalar "SELECT CONCAT(o.Status,'|',o.TotalAmount,'|',oi.Quantity,'|',oi.UnitPrice) FROM dbo.Orders o JOIN dbo.OrderItems oi ON oi.OrderId=o.OrderId WHERE o.OrderId=213") -eq 'Cancelled|5000.00|1000|5.00' -and (Scalar "SELECT CONCAT(FromStatus,'>',ToStatus,'|',ChangedByName) FROM dbo.OrderStatusHistory WHERE OrderId=213") -eq 'Paid>Cancelled|Test Manager')
    $paidAfter = [decimal](Send 'GET' 'tenant/1/reports/overview' $adm $null).Json.paidSales
    Assert-True 'H3d paid sales drop by exactly 5,000 (the phantom sale)' (($paidBefore - $paidAfter) -eq 5000) "before=$paidBefore after=$paidAfter"
    Assert-True 'H3e second cancellation refused' ((Send 'POST' 'tenant/1/orders/213/cancel' $mgr '{"reason":"again"}').Json.error -eq 'AlreadyCancelled')
    Send 'POST' 'tenant/1/orders/212/deliver' $staff $null | Out-Null
    $r = Send 'POST' 'tenant/1/returns' $staff (ReturnJson 212 (Line 212) 1 (K))
    Assert-True 'H4 return of non-deducted order 212 refused (NotEligible), nothing claimed' ($r.Status -eq 409 -and $r.Json.error -eq 'NotEligible' -and (Scalar "SELECT COUNT(*) FROM dbo.OrderItemReturnBalances WHERE OrderItemId=(SELECT MIN(OrderItemId) FROM dbo.OrderItems WHERE OrderId=212)") -eq '0')
    $pend = [int](Scalar "SELECT MIN(OrderId) FROM dbo.Orders WHERE Status='Pending'")
    $r = Send 'POST' "tenant/1/orders/$pend/cancel" $mgr '{"reason":"Customer withdrew before payment"}'
    Assert-True 'H5 historical Pending order cancelled with no stock movement' ($r.Status -eq 200 -and $r.Json.data.releasedLines -eq 0 -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE OrderId=$pend") -eq '0')

    # ---------- 10. Cancellation of a deducted (Stage B/C) order before fulfillment ----------
    Send 'PUT' "tenant/1/inventory/$($prod['H'])?branchId=$dvo" $mgr '{"quantityOnHand":5}' | Out-Null
    $o8 = Sell $prod['H'] 3 $dvo
    $r = Send 'POST' "tenant/1/orders/$o8/cancel" $mgr '{"reason":"Customer changed mind before pickup"}'
    Assert-True 'C1 cancel releases the verified deduction to the SAME branch (DVO-D 2 -> 5)' ($r.Status -eq 200 -and $r.Json.data.releasedLines -eq 1 -and (Stock $dvo $prod['H']) -eq 5 -and (Stock 1 $prod['H']) -eq 10 -and (Company $prod['H']) -eq 15) "$($r.Status) $($r.Body)"
    Assert-True 'C1b second cancel refused, no double release' ((Send 'POST' "tenant/1/orders/$o8/cancel" $mgr '{"reason":"again"}').Status -eq 409 -and (Stock $dvo $prod['H']) -eq 5 -and (Scalar "SELECT COUNT(*) FROM dbo.StockMovements WHERE OrderId=$o8 AND MovementType='CancelRelease'") -eq '1')
    Assert-True 'C1c delivered order cannot be cancelled (use a return)' ((Send 'POST' "tenant/1/orders/$o1/cancel" $mgr '{"reason":"x"}').Json.error -eq 'InvalidStatus')
    $o9 = Sell $prod['H'] 1 $dvo
    Assert-True 'C1d cancelled order cannot be returned' ((Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o8 (Line $o8) 1 (K))).Json.error -eq 'InvalidStatus')

    # Return request cancelled before receipt frees the claim
    $o10 = Sell $prod['H'] 2 $dvo; Send 'POST' "tenant/1/orders/$o10/deliver" $staff $null | Out-Null
    $rc = [int](Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o10 (Line $o10) 2 (K))).Json.data.salesReturnId
    Assert-True 'C2 Staff cannot cancel a return (403); Manager can' ((Send 'POST' "tenant/1/returns/$rc/cancel" $staff '{"reason":"x"}').Status -eq 403 -and (Send 'POST' "tenant/1/returns/$rc/cancel" $mgr '{"reason":"Customer kept it"}').Status -eq 200)
    Assert-True 'C2b claim released (0/2) and a new return is allowed again' ((Scalar "SELECT CONCAT(ReturnedQuantity,'/',EligibleQuantity) FROM dbo.OrderItemReturnBalances WHERE OrderItemId=$(Line $o10)") -eq '0/2' -and (Send 'POST' 'tenant/1/returns' $staff (ReturnJson $o10 (Line $o10) 2 (K))).Status -eq 200)

    # ---------- Security ----------
    Assert-True 'X1 Super Admin cannot read returns (403)' ((Send 'GET' 'tenant/1/returns' $sa $null).Status -eq 403)
    Assert-True 'X2 other company Admin cannot read or create Company 1 returns (403)' ((Send 'GET' 'tenant/1/returns' $adm2 $null).Status -eq 403 -and (Send 'POST' 'tenant/1/returns' $adm2 (ReturnJson $o7 (Line $o7) 1 (K))).Status -eq 403)
    Assert-True 'X3 anonymous -> 401' ((Send 'GET' 'tenant/1/returns' $null $null).Status -eq 401)
    Assert-True 'X4 order lookup works for Staff' ((Send 'GET' 'tenant/1/orders/lookup?term=213' $staff $null).Status -eq 200)

    # ---------- Global invariants ----------
    $branchRecon = "SELECT COUNT(*) FROM dbo.BranchInventories b LEFT JOIN (SELECT ISNULL(BranchId,1) BranchId, ProductId, Bucket, SUM(QuantityChange) t FROM dbo.StockMovements GROUP BY ISNULL(BranchId,1), ProductId, Bucket) m ON m.BranchId=b.BranchId AND m.ProductId=b.ProductId AND m.Bucket=b.Bucket WHERE b.Quantity <> ISNULL(m.t,0)"
    $orphan = "SELECT COUNT(*) FROM (SELECT ISNULL(BranchId,1) BranchId, ProductId, Bucket, SUM(QuantityChange) t FROM dbo.StockMovements GROUP BY ISNULL(BranchId,1), ProductId, Bucket) m WHERE m.t <> 0 AND NOT EXISTS (SELECT 1 FROM dbo.BranchInventories b WHERE b.BranchId=m.BranchId AND b.ProductId=m.ProductId AND b.Bucket=m.Bucket)"
    $companyRecon = "SELECT COUNT(*) FROM dbo.Inventories i LEFT JOIN (SELECT ProductId, SUM(Quantity) t FROM dbo.BranchInventories WHERE Bucket='Available' GROUP BY ProductId) b ON b.ProductId=i.ProductId WHERE i.QuantityOnHand <> ISNULL(b.t,0)"
    $stageBRecon = "SELECT COUNT(*) FROM dbo.Inventories i LEFT JOIN (SELECT ProductId, SUM(QuantityChange) t FROM dbo.StockMovements WHERE Bucket='Available' GROUP BY ProductId) m ON m.ProductId=i.ProductId WHERE i.QuantityOnHand <> ISNULL(m.t,0)"
    Assert-True 'G1 every branch/bucket balance = its ledger rows' ((Scalar $branchRecon) -eq '0' -and (Scalar $orphan) -eq '0')
    Assert-True 'G2 company total = sum of branch Available' ((Scalar $companyRecon) -eq '0')
    Assert-True 'G3 Stage B invariant (Inventories = ledger Available)' ((Scalar $stageBRecon) -eq '0')
    Assert-True 'G4 no negative balances' ((Scalar "SELECT (SELECT COUNT(*) FROM dbo.Inventories WHERE QuantityOnHand<0)+(SELECT COUNT(*) FROM dbo.BranchInventories WHERE Quantity<0)") -eq '0')
    Assert-True 'G5 historical order lines unchanged; historical orders unchanged except the audited status changes' (
        $before['OrderItems'] -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))) FROM dbo.OrderItems WHERE OrderId <= $maxOrderBefore") -and
        $before['OrdersNoSt'] -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, ClientRequestId, BranchId))) FROM dbo.Orders WHERE OrderId <= $maxOrderBefore") -and
        (Scalar "SELECT COUNT(*) FROM dbo.Orders o WHERE o.OrderId <= $maxOrderBefore AND o.Status IN ('Cancelled','DeliveryRejected','OutForDelivery') AND NOT EXISTS (SELECT 1 FROM dbo.OrderStatusHistory h WHERE h.OrderId=o.OrderId)") -eq '0')
    Assert-True 'G6 pre-Stage-D ledger rows unchanged' ($before['Ledger'] -eq (Scalar "SELECT CONCAT(COUNT(*), ':', CHECKSUM_AGG(BINARY_CHECKSUM(StockMovementId, ProductId, BranchId, Bucket, MovementType, QuantityChange, QuantityBefore, QuantityAfter, OrderId, SourceId))) FROM dbo.StockMovements WHERE StockMovementId <= $maxMoveBefore"))
    $ErrorActionPreference = 'Continue'
    $t1 = & sqlcmd -S $Server -E -I -b -d $testTenant -Q "UPDATE dbo.ReturnDispositions SET Action='x'" 2>&1 | Out-String; $e1 = $LASTEXITCODE
    $t2 = & sqlcmd -S $Server -E -I -b -d $testTenant -Q "DELETE FROM dbo.OrderStatusHistory" 2>&1 | Out-String; $e2 = $LASTEXITCODE
    $t3 = & sqlcmd -S $Server -E -I -b -d $testTenant -Q "UPDATE dbo.OrderItemReturnBalances SET ReturnedQuantity = EligibleQuantity + 1" 2>&1 | Out-String; $e3 = $LASTEXITCODE
    Assert-True 'G7 decision log and order status history are append-only' ($e1 -ne 0 -and $t1 -match 'append-only' -and $e2 -ne 0 -and $t2 -match 'append-only')
    Assert-True 'G8 database refuses claimed > eligible (CHECK)' ($e3 -ne 0 -and $t3 -match 'CK_OrderItemReturnBalances_Range')
    $ErrorActionPreference = 'Stop'
    Assert-True 'G9 no server errors (500) logged' (-not (Select-String -Path $apiLog -Pattern 'An unhandled exception' -Quiet))
}
finally {
    if ($api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force }
    Remove-Item Env:\ConnectionStrings__MasterCrm -ErrorAction SilentlyContinue
    Remove-Item Env:\ASPNETCORE_URLS -ErrorAction SilentlyContinue
    $http.Dispose()
}

$results | Format-Table -AutoSize | Out-String -Width 230
$failed = @($results | Where-Object Result -eq 'FAIL').Count
"TOTAL: $($results.Count)  PASSED: $($results.Count - $failed)  FAILED: $failed"
if ($failed -gt 0) { exit 1 }
