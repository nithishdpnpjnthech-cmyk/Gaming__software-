# M02 final acceptance against the live API on 127.0.0.1:5289 (isolated demo database gcms_dm_pay_demo).
# Records a payment, retries it, tries the key with a different payload, then reconciles receipts, invoices and cash.
$ErrorActionPreference = 'Stop'
$base = 'http://127.0.0.1:5289/api'
$psql = 'C:\Program Files\PostgreSQL\17\bin\psql.exe'
function Show($title, $obj) { "`n### $title"; ($obj | ConvertTo-Json -Depth 8) }
function Call($method, $path, $body, [hashtable]$headers = @{}) {
    $h = @{ Authorization = "Bearer $script:token" } + $headers
    $json = if ($null -ne $body) { $body | ConvertTo-Json -Depth 6 } else { $null }
    try {
        $r = Invoke-WebRequest -Method $method -Uri "$base$path" -Headers $h -ContentType 'application/json' -Body $json -UseBasicParsing
        [pscustomobject]@{ Status = [int]$r.StatusCode; Replayed = $r.Headers['Idempotent-Replayed']; Body = ($r.Content | ConvertFrom-Json) }
    } catch {
        $resp = $_.Exception.Response
        $text = (New-Object IO.StreamReader($resp.GetResponseStream())).ReadToEnd()
        [pscustomobject]@{ Status = [int]$resp.StatusCode; Replayed = $null; Body = ($text | ConvertFrom-Json) }
    }
}

# Repo seed test account on a localhost demo database.
$login = Invoke-RestMethod -Method Post -Uri "$base/auth/login" -ContentType 'application/json' -Body (@{ username = 'admin'; password = 'Admin@12345' } | ConvertTo-Json)
$script:token = $login.token
"Logged in as seed admin (token not shown)."

$devices = & $psql -h 127.0.0.1 -p 5456 -U drill_admin -d gcms_dm_pay_demo -Atc "select id from devices where device_code like 'PAYDEMO-%' order by device_code"
$sessions = foreach ($d in $devices[0..1]) {
    (Call Post '/sessions/start' @{ deviceId = $d; customerName = 'M02 acceptance'; durationMinutes = 60; pricingType = 'HOURLY' } @{ 'Idempotency-Key' = [guid]::NewGuid().ToString() }).Body
}
$inv1 = (Call Get "/billing/invoices?sessionId=$($sessions[0].id)").Body[0]
$inv2 = (Call Get "/billing/invoices?sessionId=$($sessions[1].id)").Body[0]
"Invoice 1: $($inv1.invoiceNumber) total $($inv1.totalAmount) $($inv1.invoiceStatus)"
"Invoice 2: $($inv2.invoiceNumber) total $($inv2.totalAmount) $($inv2.invoiceStatus)"

$shift = (Call Post '/cash-drawer/shifts/open' @{ openingBalance = 1000; notes = 'M02 acceptance' }).Body
"Cash drawer shift opened with 1000.00"

$key = "accept-$([guid]::NewGuid().ToString('N'))"
$pay = @{ amount = $inv1.totalAmount; paymentMethod = 'CASH'; idempotencyKey = $key }
$first = Call Post "/billing/invoices/$($inv1.id)/payments" $pay
Show "1. Record cash payment -> HTTP $($first.Status)" $first.Body
$retry = Call Post "/billing/invoices/$($inv1.id)/payments" $pay
Show "2. Retry with the same key -> HTTP $($retry.Status), Idempotent-Replayed: $($retry.Replayed)" @{ replayed = $retry.Body.replayed; paymentId = $retry.Body.payment.id; receiptNumber = $retry.Body.receipt.receiptNumber }
"Same payment id: $($first.Body.payment.id -eq $retry.Body.payment.id); same receipt: $($first.Body.receipt.receiptNumber -eq $retry.Body.receipt.receiptNumber)"
$reuse = Call Post "/billing/invoices/$($inv1.id)/payments" @{ amount = 1; paymentMethod = 'CASH'; idempotencyKey = $key; allowPartial = $true }
Show "3. Same key, different payload -> HTTP $($reuse.Status)" $reuse.Body

$half = [math]::Floor($inv2.totalAmount * 50) / 100
$upi = Call Post "/billing/invoices/$($inv2.id)/payments" @{ amount = $half; paymentMethod = 'UPI'; reference = 'UPI-ACCEPT-001'; idempotencyKey = [guid]::NewGuid().ToString(); allowPartial = $true }
"4. UPI partial $half -> HTTP $($upi.Status), outstanding $($upi.Body.invoice.outstanding), receipt $($upi.Body.receipt.receiptNumber)"
$card = Call Post "/billing/invoices/$($inv2.id)/payments" @{ amount = $upi.Body.invoice.outstanding; paymentMethod = 'CARD'; reference = 'CARD-ACCEPT-001'; idempotencyKey = [guid]::NewGuid().ToString() }
"5. Card remainder $($upi.Body.invoice.outstanding) -> HTTP $($card.Status), invoice $($card.Body.invoice.invoiceStatus), outstanding $($card.Body.invoice.outstanding)"

$drawer = (Call Get "/cash-drawer/reconciliation?shiftId=$($shift.id)").Body.activeShift
"6. Drawer expected closing cash: $($drawer.expectedClosingCash) (opening $($drawer.openingBalance) + cash $($drawer.cashReceived))"
$closed = (Call Post "/cash-drawer/shifts/$($shift.id)/close" @{ actualClosingCash = $drawer.expectedClosingCash; notes = 'Counted at day end' }).Body
"7. Shift closed: counted $($closed.actualClosingCash), discrepancy $($closed.discrepancy)"

$today = (Get-Date).ToUniversalTime().AddHours(5.5).ToString('yyyy-MM-dd')
$record = Call Post '/billing/reconciliation/daily' @{ businessDate = $today; notes = 'M02 acceptance run' }
Show "8. Day-end reconciliation for $today -> HTTP $($record.Status)" $record.Body
$again = Call Post '/billing/reconciliation/daily' @{ businessDate = $today }
"9. Recording the same day again -> HTTP $($again.Status): $($again.Body.message)"

"`n### 10. Database: payments for the two invoices"
& $psql -h 127.0.0.1 -p 5456 -U drill_admin -d gcms_dm_pay_demo -c "select p.payment_type, p.payment_method, p.amount, p.payment_status, p.payment_reference, left(p.idempotency_key, 20) as key, r.receipt_number, r.outstanding_after from session_payments p left join payment_receipts r on r.payment_id = p.id where p.invoice_id in ('$($inv1.id)','$($inv2.id)') order by p.paid_at"
& $psql -h 127.0.0.1 -p 5456 -U drill_admin -d gcms_dm_pay_demo -c "select count(*) as rows_for_retried_key from session_payments where idempotency_key = '$key'"
& $psql -h 127.0.0.1 -p 5456 -U drill_admin -d gcms_dm_pay_demo -c "select i.invoice_number, i.total_amount, i.invoice_status, coalesce(sum(p.amount),0) as ledger_sum, (select coalesce(sum(amount),0) from payment_receipts r where r.invoice_id = i.id) as receipts_sum from session_invoices i left join session_payments p on p.invoice_id = i.id and p.payment_status in ('PAID','REFUNDED') where i.id in ('$($inv1.id)','$($inv2.id)') group by i.id order by i.invoice_number"
& $psql -h 127.0.0.1 -p 5456 -U drill_admin -d gcms_dm_pay_demo -c "select business_date, status, net_collected, receipts_total, cash_net, upi_net, card_net, expected_closing_cash, counted_cash, cash_difference, payments_without_receipt from payment_reconciliations"

