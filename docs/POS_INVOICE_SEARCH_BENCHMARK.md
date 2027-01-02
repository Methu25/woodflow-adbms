# Showroom POS Invoice History — `EXPLAIN (ANALYZE, BUFFERS)` Benchmark

**Owner:** Member 1 — Yohan Methusael E J (`36999`)  
**Migration:** [028_pos_invoice_history_indexes.sql](../database/migrations/028_pos_invoice_history_indexes.sql)  
**Benchmark Script:** [pos_invoice_history_explain_analyze.sql](../database/benchmarks/pos_invoice_history_explain_analyze.sql)  
**Environment:** PostgreSQL 16.16 (`woodflow_db`, Windows x64), **2,500 synthetic `showroom_invoices` + line items** inserted and rolled back inside a single transaction (`BEGIN; ... ROLLBACK;`). Zero synthetic rows persisted.

---

## Summary Comparison (Proposal SLA: `< 40 ms`)

| Query | Before (No Index) | After (Migration `028`) | Speedup | Plan Change |
| :--- | :---: | :---: | :---: | :--- |
| **Q1:** Recent 100 Invoices (unfiltered) | `0.801 ms` (`49` buffers) | **`0.080 ms`** (`7` buffers) | **10.0× faster** | `Seq Scan + top-N heapsort` → `Index Scan using idx_showroom_invoices_date_id_desc` + `Memoize` |
| **Q2:** Recent 100 `CASH` Invoices | `0.388 ms` (`49` buffers) | **`0.098 ms`** (`12` buffers) | **4.0× faster** | `Seq Scan + Filter (1,673 removed) + Sort` → `Index Scan using idx_showroom_invoices_date_id_desc` + `Memoize` |
| **Q3:** Line-Item Batch Load (`100` invoices) | `1.060 ms` (`80` buffers) | **`0.080 ms`** | **13.3× faster** | `Seq Scan (2,415 removed)` → `Index Scan using idx_showroom_invoice_items_invoice_id` + `Index Only Scan` |

All three Invoice History queries execute in **`< 0.10 ms`** at 2,500+ invoices — well under the Final Proposal's **`< 40 ms`** target.

---

## Indexes Added in Migration `028`

```sql
CREATE INDEX IF NOT EXISTS idx_showroom_invoices_date_id_desc
    ON public.showroom_invoices (invoice_date DESC, invoice_id DESC);

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_mode_date_desc
    ON public.showroom_invoices (payment_mode, invoice_date DESC, invoice_id DESC);

CREATE INDEX IF NOT EXISTS idx_showroom_invoice_items_invoice_id
    ON public.showroom_invoice_items (invoice_id);

CREATE INDEX IF NOT EXISTS idx_cash_counter_tx_invoice_void
    ON public.cash_counter_transactions (invoice_id)
    WHERE transaction_type = 'VOID_REFUND';
```

---

## Raw PostgreSQL 16 `EXPLAIN (ANALYZE, BUFFERS)` Output

### Q1 — Recent 100 Invoices (Before)
```text
Limit  (cost=190.42..190.67 rows=100 width=79) (actual time=0.779..0.786 rows=100 loops=1)
  Buffers: shared hit=49
  ->  Sort  (cost=190.42..196.70 rows=2513 width=79) (actual time=0.778..0.781 rows=100 loops=1)
        Sort Key: si.invoice_date DESC, si.invoice_id DESC
        Sort Method: top-N heapsort  Memory: 40kB
        ->  Hash Left Join  (cost=14.50..94.37 rows=2513 width=79) (actual time=0.015..0.483 rows=2513 loops=1)
              ->  Seq Scan on showroom_invoices si  (cost=0.00..73.13 rows=2513 width=51)
              ->  Hash -> Seq Scan on customers c
Planning Time: 0.298 ms
Execution Time: 0.801 ms
```

### Q1 — Recent 100 Invoices (After Migration `028`)
```text
Limit  (cost=0.44..11.06 rows=100 width=79) (actual time=0.028..0.062 rows=100 loops=1)
  Buffers: shared hit=5 read=2
  ->  Nested Loop Left Join  (cost=0.44..267.38 rows=2513 width=79) (actual time=0.028..0.057 rows=100 loops=1)
        ->  Index Scan using idx_showroom_invoices_date_id_desc on showroom_invoices si  (actual time=0.020..0.031 rows=100 loops=1)
        ->  Memoize  (Hits: 99  Misses: 1)
              ->  Index Scan using customers_pkey on customers c
Planning Time: 0.185 ms
Execution Time: 0.080 ms
```

### Q2 — Recent 100 `CASH` Invoices (Before)
```text
Limit  (cost=128.27..128.52 rows=100 width=79) (actual time=0.372..0.378 rows=100 loops=1)
  Buffers: shared hit=49
  ->  Sort  (cost=128.27..130.37 rows=840 width=79)
        Sort Method: top-N heapsort  Memory: 39kB
        ->  Hash Left Join -> Seq Scan on showroom_invoices si
              Filter: ((payment_mode)::text = 'CASH'::text)
              Rows Removed by Filter: 1673
Planning Time: 0.064 ms
Execution Time: 0.388 ms
```

### Q2 — Recent 100 `CASH` Invoices (After Migration `028`)
```text
Limit  (cost=0.44..28.03 rows=100 width=79) (actual time=0.008..0.087 rows=100 loops=1)
  Buffers: shared hit=11 read=1
  ->  Nested Loop Left Join  (cost=0.44..232.24 rows=840 width=79)
        ->  Index Scan using idx_showroom_invoices_date_id_desc on showroom_invoices si
              Filter: ((payment_mode)::text = 'CASH'::text)
              Rows Removed by Filter: 200
        ->  Memoize  (Hits: 99  Misses: 1)
              ->  Index Scan using customers_pkey on customers c
Planning Time: 0.073 ms
Execution Time: 0.098 ms
```

### Q3 — Line-Item Batch Load for 100 Invoices (Before)
```text
Seq Scan on showroom_invoice_items sii  (cost=169.43..258.01 rows=10 width=30) (actual time=0.333..1.050 rows=100 loops=1)
  Filter: (invoice_id = ANY ($0))
  Rows Removed by Filter: 2415
  Buffers: shared hit=80
  InitPlan 1 -> Limit -> Sort -> Seq Scan on showroom_invoices
Planning Time: 0.129 ms
Execution Time: 1.060 ms
```

### Q3 — Line-Item Batch Load for 100 Invoices (After Migration `028`)
```text
Index Scan using idx_showroom_invoice_items_invoice_id on showroom_invoice_items sii  (cost=8.65..43.34 rows=10 width=30) (actual time=0.037..0.072 rows=100 loops=1)
  Index Cond: (invoice_id = ANY ($0))
  Buffers: shared hit=205 read=2
  InitPlan 1 -> Limit -> Index Only Scan using idx_showroom_invoices_date_id_desc on showroom_invoices
Planning Time: 0.081 ms
Execution Time: 0.080 ms
```
