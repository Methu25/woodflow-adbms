using System.Globalization;
using System.Text;
using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Services;

/// <summary>
/// Zero-dependency PDF 1.4 generator for WoodFlow POS receipts, Till Z-Reports,
/// and Universal Full Payment statements (A4 portrait, Type1 Helvetica fonts).
/// </summary>
public static class PosPdfDocumentGenerator
{
    private const double PageWidth = 595.0;
    private const double PageHeight = 842.0;
    private const double MarginLeft = 40.0;
    private const double MarginRight = 555.0;
    private const double ContentWidth = MarginRight - MarginLeft;

    public static byte[] BuildPosInvoiceReceiptPdf(PosInvoiceDto invoice)
    {
        var canvas = new PdfCanvas();

        canvas.DrawHeader(
            "WIMALASIRI FURNITURE - KOTTAWA SHOWROOM",
            "OFFICIAL COUNTER RECEIPT",
            $"{invoice.InvoiceNumber}  |  {invoice.InvoiceStatus}");

        canvas.DrawKeyValuePair("Invoice Number:", invoice.InvoiceNumber, "Issued Date:", FormatDate(invoice.InvoiceDate));
        canvas.DrawKeyValuePair("Status:", invoice.InvoiceStatus, "Till / Cashier:", $"{invoice.TillNumber} / {invoice.BilledByName}");
        canvas.DrawKeyValuePair("Customer:", invoice.CustomerName, "Phone:", invoice.CustomerPhone);
        if (!string.IsNullOrWhiteSpace(invoice.CustomerAddress))
        {
            canvas.DrawSingleLine($"Delivery Address: {Truncate(invoice.CustomerAddress, 78)}", 9, bold: false, r: 0.32, g: 0.42, b: 0.52);
        }

        canvas.MoveDown(8);
        canvas.DrawDivider();
        canvas.DrawTableHeader([
            ("QTY", MarginLeft, false),
            ("SKU", MarginLeft + 34, false),
            ("ITEM DESCRIPTION", MarginLeft + 114, false),
            ("UNIT PRICE", MarginRight - 96, true),
            ("SUBTOTAL", MarginRight, true)
        ]);

        foreach (var item in invoice.Items)
        {
            var label = item.IsRefunded ? $"{item.ItemName} [REFUNDED]" : item.ItemName;
            canvas.DrawTableRow([
                (item.Quantity.ToString(CultureInfo.InvariantCulture), MarginLeft, false),
                (Truncate(item.SkuCode, 14), MarginLeft + 34, false),
                (Truncate(label, 42), MarginLeft + 114, false),
                (FormatLkr(item.UnitPrice), MarginRight - 96, true),
                (FormatLkr(item.Subtotal), MarginRight, true)
            ]);
        }

        canvas.MoveDown(6);
        canvas.DrawDivider();

        canvas.DrawSummaryRow("Subtotal", FormatLkr(invoice.SubtotalAmount));
        if (invoice.DiscountAmount > 0m)
        {
            var discLabel = string.IsNullOrWhiteSpace(invoice.DiscountCode)
                ? $"Discount ({invoice.DiscountPercent:0.##}%)"
                : $"Discount ({invoice.DiscountCode})";
            canvas.DrawSummaryRow(discLabel, "-" + FormatLkr(invoice.DiscountAmount));
        }

        if (invoice.IsCustomOrderDeposit || invoice.RemainingBalance > 0m)
        {
            var netBill = invoice.NetBillAmount > 0m
                ? invoice.NetBillAmount
                : Math.Max(0m, invoice.SubtotalAmount - invoice.DiscountAmount);
            var remaining = invoice.RemainingBalance > 0m
                ? invoice.RemainingBalance
                : Math.Max(0m, netBill - invoice.TotalAmount);
            canvas.DrawSummaryRow("Net Bill Value", FormatLkr(netBill));
            canvas.DrawSummaryRow("Retail Advance Paid", FormatLkr(invoice.TotalAmount), bold: true, highlight: true);
            canvas.DrawSummaryRow("Remaining Balance Due", FormatLkr(remaining), bold: true);
        }
        else
        {
            canvas.DrawSummaryRow("Total Paid", FormatLkr(invoice.TotalAmount), bold: true, highlight: true);
        }

        canvas.MoveDown(6);
        canvas.DrawDivider();
        canvas.DrawKeyValuePair("Payment Mode:", invoice.PaymentModeLabel, "Reference:", invoice.PaymentReference ?? invoice.TillNumber);
        canvas.DrawKeyValuePair("Cash Received:", FormatLkr(invoice.CashReceived), "Change Due:", FormatLkr(invoice.ChangeDue));

        if (!string.IsNullOrWhiteSpace(invoice.VoidReason))
        {
            canvas.MoveDown(6);
            canvas.DrawSingleLine($"Status Note: {Truncate(invoice.VoidReason, 85)}", 8.5, bold: false, r: 0.60, g: 0.11, b: 0.11);
        }

        canvas.DrawFooter("Thank you for shopping at Wimalasiri Furniture, High Level Road, Kottawa.");
        return canvas.ToPdfBytes();
    }

    public static byte[] BuildTillZReportPdf(PosTillSummaryDto till)
    {
        var canvas = new PdfCanvas();

        canvas.DrawHeader(
            "WIMALASIRI FURNITURE - KOTTAWA SHOWROOM",
            "DAILY SHIFT CLOSING REPORT (Z-REPORT)",
            $"{till.ZReportNumber}  |  {till.SessionStatus}");

        canvas.DrawKeyValuePair("Z-Report Number:", till.ZReportNumber, "Shift Date:", till.DisplayDate);
        canvas.DrawKeyValuePair("Register / Till:", till.TillNumber, "Opened At:", till.OpenedAt);
        canvas.DrawKeyValuePair("Register Status:", till.SessionStatus, "Variance Status:", till.VarianceStatus);
        canvas.DrawKeyValuePair("Closed By:", till.ClosedByName, "Verified By:", till.VerifiedByName);

        canvas.MoveDown(8);
        canvas.DrawSectionTitle("1. DAILY SALES & REVENUE SUMMARY");
        canvas.DrawSummaryRow("Opening Float", FormatLkr(till.OpeningFloat));
        canvas.DrawSummaryRow($"Cash Sales ({till.CashInvoiceCount} invoices)", FormatLkr(till.CashSalesAmount));
        canvas.DrawSummaryRow($"Card Sales ({till.CardSlipCount} terminal slips)", FormatLkr(till.CardSalesAmount));
        canvas.DrawSummaryRow($"Bank Slip Transfers ({till.BankSlipCount} slips)", FormatLkr(till.BankSlipAmount));
        canvas.DrawDivider();
        canvas.DrawSummaryRow("Gross Day Revenue (All Methods)", FormatLkr(till.GrossDayRevenue), bold: true, highlight: true);

        canvas.MoveDown(10);
        canvas.DrawSectionTitle("2. PHYSICAL CASH DENOMINATION COUNT");
        canvas.DrawTableHeader([
            ("DENOMINATION", MarginLeft, false),
            ("COUNT", MarginLeft + 240, true),
            ("SUBTOTAL", MarginRight, true)
        ]);
        canvas.DrawTableRow([("Rs. 5,000 Notes", MarginLeft, false), (till.Notes5000Count.ToString(CultureInfo.InvariantCulture), MarginLeft + 240, true), (FormatLkr(till.Notes5000Count * 5000m), MarginRight, true)]);
        canvas.DrawTableRow([("Rs. 1,000 Notes", MarginLeft, false), (till.Notes1000Count.ToString(CultureInfo.InvariantCulture), MarginLeft + 240, true), (FormatLkr(till.Notes1000Count * 1000m), MarginRight, true)]);
        canvas.DrawTableRow([("Rs. 500 Notes", MarginLeft, false), (till.Notes500Count.ToString(CultureInfo.InvariantCulture), MarginLeft + 240, true), (FormatLkr(till.Notes500Count * 500m), MarginRight, true)]);
        canvas.DrawTableRow([("Rs. 100 Notes", MarginLeft, false), (till.Notes100Count.ToString(CultureInfo.InvariantCulture), MarginLeft + 240, true), (FormatLkr(till.Notes100Count * 100m), MarginRight, true)]);
        canvas.DrawTableRow([("Rs. 50 Notes / Coins", MarginLeft, false), (till.Coins50Count.ToString(CultureInfo.InvariantCulture), MarginLeft + 240, true), (FormatLkr(till.Coins50Count * 50m), MarginRight, true)]);
        if (till.CoinsAmount > 0m)
        {
            canvas.DrawTableRow([("Small Coins (< Rs. 50)", MarginLeft, false), ("-", MarginLeft + 240, true), (FormatLkr(till.CoinsAmount), MarginRight, true)]);
        }

        canvas.MoveDown(6);
        canvas.DrawDivider();
        canvas.DrawSummaryRow("Expected Cash in Drawer (Float + Cash Sales)", FormatLkr(till.ExpectedCashAmount));
        canvas.DrawSummaryRow("Physical Counted Cash Amount", FormatLkr(till.CountedCashAmount), bold: true);
        canvas.DrawSummaryRow($"Variance ({till.VarianceStatus})", FormatLkr(till.VarianceAmount), bold: true, highlight: true);
        canvas.DrawSummaryRow("Safe Deposit Cash Amount", FormatLkr(till.SafeDepositCash), bold: true);

        canvas.MoveDown(22);
        canvas.DrawKeyValuePair("Cashier Signature: ______________________", "", "Owner Verification: ______________________", "");
        canvas.DrawFooter("WoodFlow Showroom POS Reconciliation Report - Kottawa Showroom");
        return canvas.ToPdfBytes();
    }

    public static byte[] BuildFullPaymentReceiptPdf(
        UniversalFullPaymentOrderDetailDto detail,
        FullPaymentHistoryItemDto? specificReceipt = null)
    {
        var canvas = new PdfCanvas();
        var title = specificReceipt is null
            ? "UNIVERSAL FULL PAYMENT STATEMENT"
            : $"PAYMENT RECEIPT - {specificReceipt.ReceiptNumber}";
        var sourceLabel = detail.SourceType == "CUSTOM_ORDER" ? "Custom Order" : "Showroom Retail Order";

        canvas.DrawHeader(
            "WIMALASIRI FURNITURE - KOTTAWA SHOWROOM",
            title,
            $"{detail.OrderNumber}  |  {detail.PaymentStatus}");

        canvas.DrawKeyValuePair("Order / Invoice:", detail.OrderNumber, "Order Type:", sourceLabel);
        canvas.DrawKeyValuePair("Customer:", detail.CustomerName, "Phone:", detail.CustomerPhone ?? "-");
        canvas.DrawKeyValuePair("Order Status:", detail.OrderStatus, "Payment Status:", detail.PaymentStatus);
        if (!string.IsNullOrWhiteSpace(detail.LinkedJobTicketNo))
        {
            canvas.DrawKeyValuePair("Workshop Job:", detail.LinkedJobTicketNo, "Production Stage:", detail.ProductionStage ?? "-");
        }

        if (specificReceipt is not null)
        {
            canvas.MoveDown(8);
            canvas.DrawSectionTitle("RECEIPT PAYMENT DETAILS");
            canvas.DrawSummaryRow("Receipt Number", specificReceipt.ReceiptNumber, bold: true);
            canvas.DrawSummaryRow("Payment Date", FormatDate(specificReceipt.PaymentDate));
            canvas.DrawSummaryRow("Payment Method", specificReceipt.PaymentMethodLabel);
            canvas.DrawSummaryRow("Reference", specificReceipt.ReferenceNumber ?? "-");
            canvas.DrawSummaryRow("Recorded By", specificReceipt.RecordedByName);
            canvas.DrawSummaryRow("Amount Paid (This Receipt)", FormatLkr(specificReceipt.AmountPaid), bold: true, highlight: true);
        }

        canvas.MoveDown(8);
        canvas.DrawSectionTitle("ORDERED FURNITURE ITEMS");
        canvas.DrawTableHeader([
            ("QTY", MarginLeft, false),
            ("SKU / SPEC", MarginLeft + 34, false),
            ("ITEM DESCRIPTION", MarginLeft + 134, false),
            ("UNIT PRICE", MarginRight - 96, true),
            ("SUBTOTAL", MarginRight, true)
        ]);
        foreach (var line in detail.Items)
        {
            canvas.DrawTableRow([
                (line.Quantity.ToString(CultureInfo.InvariantCulture), MarginLeft, false),
                (Truncate(line.SkuOrSpec ?? "-", 16), MarginLeft + 34, false),
                (Truncate(line.ItemName, 36), MarginLeft + 134, false),
                (FormatLkr(line.UnitPrice), MarginRight - 96, true),
                (FormatLkr(line.Subtotal), MarginRight, true)
            ]);
        }

        canvas.MoveDown(6);
        canvas.DrawDivider();
        canvas.DrawSummaryRow("Original Order Total", FormatLkr(detail.OriginalOrderTotal));
        canvas.DrawSummaryRow("Total Paid to Date", FormatLkr(detail.TotalPaid), bold: true, highlight: true);
        canvas.DrawSummaryRow("Remaining Balance", FormatLkr(detail.RemainingBalance), bold: true);

        if (specificReceipt is null && detail.Payments.Count > 0)
        {
            canvas.MoveDown(10);
            canvas.DrawSectionTitle($"PAYMENT HISTORY ({detail.Payments.Count})");
            canvas.DrawTableHeader([
                ("RECEIPT #", MarginLeft, false),
                ("DATE", MarginLeft + 128, false),
                ("METHOD", MarginLeft + 240, false),
                ("RECORDED BY", MarginLeft + 318, false),
                ("AMOUNT", MarginRight, true)
            ]);
            foreach (var p in detail.Payments.Take(12))
            {
                canvas.DrawTableRow([
                    (Truncate(p.ReceiptNumber, 20), MarginLeft, false),
                    (FormatDate(p.PaymentDate), MarginLeft + 128, false),
                    (Truncate(p.PaymentMethodLabel, 14), MarginLeft + 240, false),
                    (Truncate(p.RecordedByName, 20), MarginLeft + 318, false),
                    (FormatLkr(p.AmountPaid), MarginRight, true)
                ]);
            }
        }

        canvas.DrawFooter("WoodFlow Universal Full Payments - Official Computer-Generated Receipt");
        return canvas.ToPdfBytes();
    }

    private static string FormatLkr(decimal amount) =>
        "Rs. " + amount.ToString("#,##0.00", CultureInfo.InvariantCulture);

    private static string FormatDate(DateTimeOffset date) =>
        date.ToOffset(TimeSpan.FromHours(5.5)).ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    private static string Truncate(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..Math.Max(0, maxLen - 3)] + "...";

    private sealed class PdfCanvas
    {
        private readonly StringBuilder _stream = new();
        private double _y = PageHeight - 40.0;

        public void DrawHeader(string brand, string subtitle, string badgeText)
        {
            // Navy header banner (#073763)
            _stream.AppendLine(Invariant($"0.027 0.216 0.388 rg {MarginLeft:0.##} {_y - 58:0.##} {ContentWidth:0.##} 58 re f"));
            DrawText(brand, MarginLeft + 16, _y - 24, 13, bold: true, 1, 1, 1);
            DrawText(subtitle, MarginLeft + 16, _y - 42, 9.5, bold: false, 0.78, 0.89, 0.98);
            DrawRightText(badgeText, MarginRight - 16, _y - 33, 9.5, bold: true, 1, 1, 1);
            _y -= 78.0;
        }

        public void DrawSectionTitle(string title)
        {
            EnsureSpace(22);
            DrawText(title, MarginLeft, _y, 9.5, bold: true, 0.027, 0.216, 0.388);
            _y -= 6;
            _stream.AppendLine(Invariant($"0.086 0.522 0.773 RG 1 w {MarginLeft:0.##} {_y:0.##} m {MarginRight:0.##} {_y:0.##} l S"));
            _y -= 15;
        }

        public void DrawKeyValuePair(string leftLabel, string leftValue, string rightLabel, string rightValue)
        {
            EnsureSpace(16);
            DrawText(leftLabel, MarginLeft, _y, 8.8, bold: true, 0.32, 0.42, 0.52);
            if (!string.IsNullOrEmpty(leftValue))
                DrawText(Truncate(leftValue, 32), MarginLeft + 88, _y, 8.8, bold: false, 0.06, 0.18, 0.31);
            if (!string.IsNullOrEmpty(rightLabel))
                DrawText(rightLabel, MarginLeft + 275, _y, 8.8, bold: true, 0.32, 0.42, 0.52);
            if (!string.IsNullOrEmpty(rightValue))
                DrawText(Truncate(rightValue, 30), MarginLeft + 355, _y, 8.8, bold: false, 0.06, 0.18, 0.31);
            _y -= 16;
        }

        public void DrawSingleLine(string text, double size, bool bold, double r, double g, double b)
        {
            EnsureSpace(15);
            DrawText(text, MarginLeft, _y, size, bold, r, g, b);
            _y -= 15;
        }

        public void DrawTableHeader((string Text, double X, bool AlignRight)[] columns)
        {
            EnsureSpace(22);
            _stream.AppendLine(Invariant($"0.918 0.953 0.988 rg {MarginLeft:0.##} {_y - 12:0.##} {ContentWidth:0.##} 18 re f"));
            foreach (var col in columns)
            {
                if (col.AlignRight)
                    DrawRightText(col.Text, col.X, _y - 6, 8.0, bold: true, 0.027, 0.216, 0.388);
                else
                    DrawText(col.Text, col.X + (col.X == MarginLeft ? 4 : 0), _y - 6, 8.0, bold: true, 0.027, 0.216, 0.388);
            }
            _y -= 24;
        }

        public void DrawTableRow((string Text, double X, bool AlignRight)[] columns)
        {
            EnsureSpace(17);
            foreach (var col in columns)
            {
                if (col.AlignRight)
                    DrawRightText(col.Text, col.X, _y, 8.5, bold: false, 0.06, 0.18, 0.31);
                else
                    DrawText(col.Text, col.X + (col.X == MarginLeft ? 4 : 0), _y, 8.5, bold: false, 0.06, 0.18, 0.31);
            }
            _y -= 16;
        }

        public void DrawSummaryRow(string label, string value, bool bold = false, bool highlight = false)
        {
            EnsureSpace(18);
            if (highlight)
            {
                _stream.AppendLine(Invariant($"0.918 0.953 0.988 rg {MarginLeft:0.##} {_y - 5:0.##} {ContentWidth:0.##} 18 re f"));
            }
            var r = highlight ? 0.027 : 0.06;
            var g = highlight ? 0.216 : 0.18;
            var b = highlight ? 0.388 : 0.31;
            var size = highlight ? 10.0 : 9.0;
            DrawText(label, MarginLeft + 4, _y, size, bold || highlight, r, g, b);
            DrawRightText(value, MarginRight - 4, _y, size, bold || highlight, r, g, b);
            _y -= highlight ? 20 : 16;
        }

        public void DrawDivider()
        {
            EnsureSpace(10);
            _stream.AppendLine(Invariant($"0.812 0.886 0.953 RG 0.75 w {MarginLeft:0.##} {_y + 4:0.##} m {MarginRight:0.##} {_y + 4:0.##} l S"));
            _y -= 10;
        }

        public void DrawFooter(string text)
        {
            const double footerY = 38.0;
            _stream.AppendLine(Invariant($"0.812 0.886 0.953 RG 0.75 w {MarginLeft:0.##} {footerY + 14:0.##} m {MarginRight:0.##} {footerY + 14:0.##} l S"));
            DrawText(text, MarginLeft, footerY, 8.0, bold: false, 0.39, 0.46, 0.55);
            DrawRightText($"Generated {DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5)):yyyy-MM-dd HH:mm} IST", MarginRight, footerY, 8.0, bold: false, 0.39, 0.46, 0.55);
        }

        public void MoveDown(double points) => _y -= points;

        private void EnsureSpace(double required)
        {
            if (_y - required < 62.0)
            {
                _y = 62.0 + required;
            }
        }

        private void DrawText(string text, double x, double y, double size, bool bold, double r, double g, double b)
        {
            var font = bold ? "F2" : "F1";
            var escaped = EscapePdfText(text);
            _stream.AppendLine(Invariant($"{r:0.###} {g:0.###} {b:0.###} rg BT /{font} {size:0.##} Tf {x:0.##} {y:0.##} Td ({escaped}) Tj ET"));
        }

        private void DrawRightText(string text, double rightX, double y, double size, bool bold, double r, double g, double b)
        {
            var safe = SanitizeAscii(text);
            var estimatedWidth = EstimateTextWidth(safe, size, bold);
            DrawText(safe, Math.Max(MarginLeft, rightX - estimatedWidth), y, size, bold, r, g, b);
        }

        private static double EstimateTextWidth(string text, double size, bool bold)
        {
            double units = 0;
            foreach (var ch in text)
            {
                units += ch switch
                {
                    'i' or 'l' or 'I' or '.' or ',' or ':' or ';' or '|' or '!' or ' ' => 0.28,
                    'f' or 'j' or 'r' or 't' or '(' or ')' or '[' or ']' or '-' => 0.34,
                    'm' or 'w' or 'M' or 'W' => 0.80,
                    >= 'A' and <= 'Z' => 0.66,
                    _ => 0.53
                };
            }
            return units * size * (bold ? 1.05 : 1.0);
        }

        private static string EscapePdfText(string text)
        {
            var ascii = SanitizeAscii(text);
            return ascii
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("(", "\\(", StringComparison.Ordinal)
                .Replace(")", "\\)", StringComparison.Ordinal);
        }

        private static string SanitizeAscii(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            var sb = new StringBuilder(input.Length);
            foreach (var ch in input)
            {
                sb.Append(ch switch
                {
                    '\u00B7' or '\u2022' => '-', // middle dot / bullet
                    '\u00D7' => 'x',             // multiplication sign
                    '\u2013' or '\u2014' => '-', // en-dash / em-dash
                    '\u2018' or '\u2019' => '\'',
                    '\u201C' or '\u201D' => '"',
                    '\u2192' => '>',
                    '\u2713' => 'v',
                    >= (char)32 and <= (char)126 => ch,
                    _ => ' '
                });
            }
            return sb.ToString();
        }

        private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

        public byte[] ToPdfBytes()
        {
            var contentBytes = Encoding.ASCII.GetBytes(_stream.ToString());
            var objects = new List<byte[]>
            {
                Encoding.ASCII.GetBytes("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n"),
                Encoding.ASCII.GetBytes("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n"),
                Encoding.ASCII.GetBytes($"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth:0} {PageHeight:0}] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>\nendobj\n"),
                Encoding.ASCII.GetBytes("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n"),
                Encoding.ASCII.GetBytes("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>\nendobj\n"),
                BuildStreamObject(6, contentBytes)
            };

            using var ms = new MemoryStream();
            var header = Encoding.ASCII.GetBytes("%PDF-1.4\n%\x25\x25WoodFlow\n");
            ms.Write(header);

            var offsets = new List<long>(objects.Count + 1) { 0 };
            foreach (var obj in objects)
            {
                offsets.Add(ms.Position);
                ms.Write(obj);
            }

            var xrefOffset = ms.Position;
            var xref = new StringBuilder();
            xref.AppendLine($"xref\n0 {objects.Count + 1}");
            xref.AppendLine("0000000000 65535 f ");
            for (var i = 1; i <= objects.Count; i++)
            {
                xref.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:0000000000} 00000 n ", offsets[i]));
            }
            xref.AppendLine($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>");
            xref.AppendLine($"startxref\n{xrefOffset}\n%%EOF");
            ms.Write(Encoding.ASCII.GetBytes(xref.ToString()));
            return ms.ToArray();
        }

        private static byte[] BuildStreamObject(int objNumber, byte[] contentBytes)
        {
            var prefix = Encoding.ASCII.GetBytes($"{objNumber} 0 obj\n<< /Length {contentBytes.Length} >>\nstream\n");
            var suffix = Encoding.ASCII.GetBytes("\nendstream\nendobj\n");
            var combined = new byte[prefix.Length + contentBytes.Length + suffix.Length];
            Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
            Buffer.BlockCopy(contentBytes, 0, combined, prefix.Length, contentBytes.Length);
            Buffer.BlockCopy(suffix, 0, combined, prefix.Length + contentBytes.Length, suffix.Length);
            return combined;
        }
    }
}
