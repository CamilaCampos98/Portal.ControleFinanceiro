using System.Globalization;
using System.Text.RegularExpressions;

namespace Portal.ControleFinanceiro.Services;

public static partial class PluggyStatementComparison
{
    private static readonly CultureInfo Brazil = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jan"] = 1, ["fev"] = 2, ["mar"] = 3, ["abr"] = 4, ["mai"] = 5, ["jun"] = 6,
        ["jul"] = 7, ["ago"] = 8, ["set"] = 9, ["out"] = 10, ["nov"] = 11, ["dez"] = 12
    };

    public sealed record InvoicePurchase(DateTime PurchaseDate, string Description, decimal Amount,
        int InstallmentNumber, int TotalInstallments);
    public sealed record ComparisonRow(InvoicePurchase Invoice, string Status,
        PluggyCardTransaction? Pluggy, string Detail);
    public sealed record ComparisonResult(IReadOnlyList<ComparisonRow> Rows, int PaymentsIgnored,
        int OtherPersonIgnored)
    {
        public int Found => Rows.Count(row => row.Status == "Encontrada");
        public int Review => Rows.Count(row => row.Status == "Revisar");
        public int Missing => Rows.Count(row => row.Status == "NaoLocalizada");
    }

    public static ComparisonResult Compare(string statement, DateTime dueMonth, string person,
        IEnumerable<PluggyCardTransaction> transactions, bool separateAdditional = true)
    {
        var purchases = new List<InvoicePurchase>();
        var paymentsIgnored = 0;
        var otherPersonIgnored = 0;
        var lastPurchaseIndex = -1;
        var lines = statement.Split('\n');
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            var installment = InstallmentLine().Match(line);
            if (installment.Success)
            {
                var number = int.Parse(installment.Groups[1].Value, CultureInfo.InvariantCulture);
                var total = int.Parse(installment.Groups[2].Value, CultureInfo.InvariantCulture);
                if (lastPurchaseIndex >= 0 && number >= 1 && total >= number && total <= 120)
                    purchases[lastPurchaseIndex] = purchases[lastPurchaseIndex] with
                    { InstallmentNumber = number, TotalInstallments = total };
                continue;
            }

            var match = PurchaseLine().Match(line);
            if (!match.Success || !Months.TryGetValue(match.Groups["month"].Value, out var month)) continue;
            lastPurchaseIndex = -1;
            var day = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
            var year = dueMonth.Year - (month > dueMonth.Month ? 1 : 0);
            if (day > DateTime.DaysInMonth(year, month)) continue;
            var description = match.Groups["description"].Value.Trim();
            if (!decimal.TryParse(match.Groups["amount"].Value, NumberStyles.Number,
                    Brazil, out var amount)) continue;
            if (match.Groups["sign"].Success) amount = -Math.Abs(amount);
            if (amount <= 0 || description.Contains("pagamento com saldo", StringComparison.OrdinalIgnoreCase) ||
                description.Contains("pagamento efetuado", StringComparison.OrdinalIgnoreCase))
            {
                paymentsIgnored++;
                continue;
            }
            var additional = description.Contains("adicional", StringComparison.OrdinalIgnoreCase);
            if (separateAdditional && additional != (person == "Diego"))
            {
                otherPersonIgnored++;
                continue;
            }
            purchases.Add(new InvoicePurchase(new DateTime(year, month, day), description, amount, 1, 1));
            lastPurchaseIndex = purchases.Count - 1;
        }

        var available = transactions.Where(item => item.Person == person).ToList();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<ComparisonRow>(purchases.Count);
        var expectedBill = dueMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        foreach (var purchase in purchases)
        {
            var candidates = available.Where(item => !usedIds.Contains(item.Id) &&
                item.InstallmentNumber == purchase.InstallmentNumber &&
                item.TotalInstallments == purchase.TotalInstallments &&
                Math.Abs((OriginalDate(item) - purchase.PurchaseDate).Days) <= 1 &&
                Math.Abs(item.Amount - purchase.Amount) <= 0.01m).ToList();
            if (candidates.Count > 1)
            {
                var sameBill = candidates.Where(item => item.BillMonth == expectedBill).ToList();
                if (sameBill.Count > 0) candidates = sameBill;
            }
            if (candidates.Count > 1)
            {
                var related = candidates.Where(item => RelatedDescription(purchase.Description, item.Description)).ToList();
                if (related.Count > 0) candidates = related;
            }
            if (candidates.Count == 1)
            {
                var found = candidates[0];
                usedIds.Add(found.Id);
                var billDiffers = found.BillMonth.Length == 7 && found.BillMonth != expectedBill;
                rows.Add(new ComparisonRow(purchase, billDiffers ? "Revisar" : "Encontrada", found,
                    billDiffers ? $"A Pluggy atribuiu esta compra à fatura {found.BillMonth}." :
                    "Data, parcela e valor conferem (tolerância de um dia e um centavo)."));
                continue;
            }
            if (candidates.Count > 1)
            {
                rows.Add(new ComparisonRow(purchase, "Revisar", null,
                    "Mais de uma transação da Pluggy pode corresponder a esta compra."));
                continue;
            }
            var near = available.Where(item => !usedIds.Contains(item.Id) &&
                item.InstallmentNumber == purchase.InstallmentNumber &&
                item.TotalInstallments == purchase.TotalInstallments &&
                (item.BillMonth == expectedBill || item.BillMonth.Length == 0) &&
                RelatedDescription(purchase.Description, item.Description) &&
                (Math.Abs((OriginalDate(item) - purchase.PurchaseDate).Days) <= 1 ||
                 Math.Abs(item.Amount - purchase.Amount) <= 0.05m)).ToList();
            rows.Add(new ComparisonRow(purchase, near.Count == 0 ? "NaoLocalizada" : "Revisar",
                near.Count == 1 ? near[0] : null,
                near.Count == 0 ? "Não localizada nas transações retornadas pela Pluggy." :
                "Possível correspondência com diferença de data ou valor; confira a fatura."));
        }
        return new ComparisonResult(rows, paymentsIgnored, otherPersonIgnored);
    }

    private static DateTime OriginalDate(PluggyCardTransaction item) =>
        item.PurchaseDate?.Date ?? (item.TotalInstallments > 1
            ? item.InstallmentDate.AddMonths(1 - item.InstallmentNumber).Date : item.Date.Date);

    private static bool RelatedDescription(string left, string right)
    {
        static IEnumerable<string> Words(string text) => Regex.Split(text.ToLowerInvariant(), "[^a-z0-9]+")
            .Where(word => word.Length >= 5 && word is not ("virtual" or "adicional"));
        var first = Words(left).ToList();
        return first.Count > 0 && Words(right).Any(word => first.Any(other =>
            word.StartsWith(other, StringComparison.Ordinal) ||
            other.StartsWith(word, StringComparison.Ordinal)));
    }

    [GeneratedRegex(@"^(?<day>\d{1,2})\s+(?<month>[a-zç]{3})\.\s+(?<description>.+?)\s+(?<sign>-)?R\$\s*(?<amount>-?[\d.]+,\d{2})\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PurchaseLine();

    [GeneratedRegex(@"^parcela\s+(\d+)\s+de\s+(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallmentLine();
}
