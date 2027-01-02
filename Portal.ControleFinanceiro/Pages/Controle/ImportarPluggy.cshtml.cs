using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.ControleFinanceiro.Models;
using Portal.ControleFinanceiro.Services;

namespace Portal.ControleFinanceiro.Pages.Controle;

[Authorize]
public sealed class ImportarPluggyModel : PageModel
{
    private const string CartaoCamila = "Itau Titular";
    private const string CartaoDiego = "Itau Adicional";
    private const string CartaoBradesco = "Bradesco Titular";
    private const string FonteFixa = "Salario";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly PluggyCardService _pluggy;
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public ImportarPluggyModel(PluggyCardService pluggy, IConfiguration configuration, IHttpClientFactory httpClientFactory)
    {
        _pluggy = pluggy;
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
    }

    [BindProperty(SupportsGet = true)] public string? Pessoa { get; set; }
    [BindProperty(SupportsGet = true)] public string? Cartao { get; set; }
    [BindProperty(SupportsGet = true)] public string? Origem { get; set; }
    [BindProperty] public List<string> Selecionados { get; set; } = new();
    [BindProperty] public Dictionary<string, string> Categorias { get; set; } = new();
    [BindProperty] public CorrecaoInput Correcao { get; set; } = new();
    [BindProperty] public string MesVencimentoConferencia { get; set; } = "";
    [BindProperty] public string TextoFaturaConferencia { get; set; } = "";
    public PluggyStatementComparison.ComparisonResult? ComparacaoFatura { get; private set; }
    [TempData] public string? Aviso { get; set; }
    [TempData] public string? AlertaImportacao { get; set; }
    public string? Erro { get; private set; }
    public bool SelecaoValida => TrySelection(out _, out _);
    public bool Configurado => TrySelection(out var source, out _) && _pluggy.IsConfiguredFor(source);
    public string Titulo => "Conferir compras Open Finance";
    public string PessoaSelecionada => TrySelection(out _, out var person) ? person : "Camila";
    public string CartaoSelecionado => TrySelection(out var source, out _) && source != PluggyCardSource.Itau
        ? "bradesco" : "itau";
    public string CartoesInformados => (CartaoSelecionado, PessoaSelecionada) switch
    {
        ("bradesco", "Camila") => "Finais 6311 e 0442: Camila, Bradesco Titular.",
        ("bradesco", "Diego") => "Finais 7937 e 2243: Diego, Bradesco Titular.",
        ("itau", "Diego") => "Finais 5169 e 3008: Diego, Itaú Adicional.",
        _ => "Finais 8930 e 6235: Camila, Itaú Titular."
    };
    public string? FaturaAberta { get; private set; }
    public bool FaturaCalculadaPelaPlanilha { get; private set; }
    public string FaturaAbertaTexto => FaturaAberta is null ? "" :
        DateTime.ParseExact(FaturaAberta, "yyyy-MM", CultureInfo.InvariantCulture)
            .ToString("MMMM 'de' yyyy", CultureInfo.GetCultureInfo("pt-BR"));
    public IReadOnlyList<PluggyCardTransaction> Compras { get; private set; } = Array.Empty<PluggyCardTransaction>();
    public IReadOnlyList<PluggyCardTransaction> ComprasVisiveis => Compras
        .Where(compra => !Conferencia.TryGetValue(compra.Id, out var resultado) ||
            resultado.Status != "Existente" &&
            !(CandidatoSeguro(compra, resultado) is { } item && compra.Amount < item.Valor))
        .ToList();
    public IReadOnlyList<(PluggyCardTransaction Compra, LancamentoConferencia Candidato)> AjustesMaiores => Compras
        .Select(compra => (Compra: compra, Candidato: Conferencia.TryGetValue(compra.Id, out var resultado)
            ? CandidatoSeguro(compra, resultado) : null))
        .Where(item => item.Candidato is not null && item.Compra.Amount > item.Candidato.Valor)
        .GroupBy(item => item.Candidato!.IdLancamento)
        .Where(grupo => grupo.Count() == 1)
        .Select(grupo => (grupo.First().Compra, grupo.First().Candidato!)).ToList();
    public IReadOnlyDictionary<string, ResultadoConferencia> Conferencia { get; private set; } =
        new Dictionary<string, ResultadoConferencia>();
    public bool ConferenciaDisponivel { get; private set; }

    public sealed record LancamentoConferencia(int Linha, DateTime Data, decimal Valor, string Pessoa,
        string Cartao, string Parcela, string Descricao, string IdLancamento = "",
        string FormaPgto = "", string Fonte = "", string MesAno = "", string Categoria = "");
    public sealed record ResultadoConferencia(string Id, string Status,
        LancamentoConferencia? Correspondente, int QuantidadeCorrespondencias,
        IReadOnlyList<LancamentoConferencia>? Candidatos = null, string CategoriaSugerida = "");
    public sealed record ResultadoAjusteValores(int ComprasAtualizadas, int ParcelasAtualizadas,
        int ComprasParaRevisaoManual);

    public static DateTime DataEsperadaCandidato(PluggyCardTransaction compra, LancamentoConferencia candidato)
    {
        var numero = candidato.Parcela.Split('/').FirstOrDefault();
        return int.TryParse(numero, out var parcela) && parcela >= 1 && parcela <= compra.TotalInstallments
            ? compra.InstallmentDate.AddMonths(parcela - compra.InstallmentNumber)
            : compra.InstallmentDate;
    }

    private LancamentoConferencia? CandidatoSeguro(PluggyCardTransaction compra, ResultadoConferencia resultado)
    {
        if (resultado.Status != "Revisar" || resultado.QuantidadeCorrespondencias != 1 ||
            resultado.Candidatos is not { Count: 1 } || compra.Person != PessoaSelecionada ||
            !string.Equals(resultado.Candidatos[0].Cartao, CardForSelection(), StringComparison.OrdinalIgnoreCase))
            return null;
        var candidato = resultado.Candidatos[0];
        if (string.IsNullOrWhiteSpace(candidato.IdLancamento) ||
            string.IsNullOrWhiteSpace(candidato.FormaPgto) || string.IsNullOrWhiteSpace(candidato.Fonte) ||
            !string.Equals(candidato.Pessoa, compra.Person, StringComparison.OrdinalIgnoreCase) ||
            Math.Abs((DataEsperadaCandidato(compra, candidato).Date - candidato.Data.Date).Days) > 1 ||
            !DescricaoRelacionada(compra.Description, candidato.Descricao))
            return null;
        var partes = candidato.Parcela.Split('/');
        if (string.IsNullOrWhiteSpace(candidato.Parcela) && compra.TotalInstallments != 1)
            return null;
        if (partes.Length == 2 && int.TryParse(partes[1], out var total) && total != compra.TotalInstallments)
            return null;
        return candidato;
    }

    private string CardForSelection() => TrySelection(out var source, out var person)
        ? CardFor(source, person) : "";

    private static bool DescricaoRelacionada(string a, string b)
    {
        static IEnumerable<string> Termos(string texto)
        {
            var normalized = texto.Normalize(NormalizationForm.FormD);
            var clean = new StringBuilder(normalized.Length);
            foreach (var c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                clean.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
            return clean.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(term => term.Length >= 5);
        }
        var left = Termos(a).ToList();
        return left.Count > 0 && Termos(b).Any(term => left.Any(other =>
            term.StartsWith(other, StringComparison.Ordinal) ||
            other.StartsWith(term, StringComparison.Ordinal)));
    }

    public sealed class CorrecaoInput
    {
        public string TransactionId { get; set; } = "";
        public int Linha { get; set; }
        public string Compra { get; set; } = "";
        public string Valor { get; set; } = "";
        public DateTime? Data { get; set; }
        public string Pessoa { get; set; } = "";
        public string Cartao { get; set; } = "";
        public string FormaPgto { get; set; } = "";
        public string Fonte { get; set; } = "";
        public string Categoria { get; set; } = "";
    }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await CarregarAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostConferirFaturaAsync(CancellationToken cancellationToken)
    {
        if (!TrySelection(out var source, out var person) ||
            !DateTime.TryParseExact(MesVencimentoConferencia + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dueMonth) ||
            string.IsNullOrWhiteSpace(TextoFaturaConferencia) || TextoFaturaConferencia.Length > 100_000)
        {
            Erro = "Selecione pessoa, cartão e mês de vencimento e cole os lançamentos da fatura (até 100 mil caracteres).";
            await CarregarAsync(cancellationToken);
            return Page();
        }

        try
        {
            var transactions = await _pluggy.ReadTransactionsAsync(source, cancellationToken);
            ComparacaoFatura = PluggyStatementComparison.Compare(TextoFaturaConferencia, dueMonth,
                person, transactions, source == PluggyCardSource.Itau);
            if (ComparacaoFatura.Rows.Count == 0)
                Erro = "Nenhuma compra desta pessoa foi reconhecida no texto colado. Confira o formato e o cartão.";
        }
        catch (Exception)
        {
            Erro = "Não foi possível consultar as transações históricas na Pluggy. Nenhum dado foi importado.";
        }
        var comparisonError = Erro;
        await CarregarAsync(cancellationToken);
        Erro = comparisonError ?? Erro;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!TrySelection(out var source, out var selectedPerson))
        {
            Erro = "Escolha uma pessoa e um cartão válidos.";
            return Page();
        }
        if (Selecionados.Count == 0)
        {
            Erro = "Selecione pelo menos uma compra para confirmar.";
            await CarregarAsync(cancellationToken);
            return Page();
        }

        try
        {
            var all = await _pluggy.ReadTransactionsAsync(source, cancellationToken);
            using var api = _httpClientFactory.CreateClient();
            var apiUrl = _configuration["UrlApi"] ?? throw new InvalidOperationException("API financeira não configurada.");
            var openBill = await ResolveOpenBillAsync(api, apiUrl, all, source, selectedPerson, cancellationToken);
            if (openBill is null)
            {
                await CarregarAsync(cancellationToken);
                Erro = "Não foi possível identificar a fatura aberta. Nenhuma compra foi importada.";
                return Page();
            }
            var available = ForOpenBill(all, openBill).Where(item => item.Person == selectedPerson)
                .ToDictionary(item => item.Id);
            using var compatibility = await api.GetAsync($"{apiUrl}Compra/ImportacaoPluggyDisponivel", cancellationToken);
            if (!compatibility.IsSuccessStatusCode)
            {
                await CarregarAsync(cancellationToken);
                Erro = "A API financeira ainda não recebeu a atualização das datas. Nenhuma compra foi importada; tente novamente após a atualização do servidor.";
                return Page();
            }
            var conferencia = await ConferirAsync(api, apiUrl, available.Values.ToList(), source, cancellationToken);
            if (conferencia is null)
            {
                await CarregarAsync(cancellationToken);
                Erro = "Não foi possível conferir as compras com a planilha. Nenhuma compra foi importada.";
                return Page();
            }
            var selecao = Selecionados.Distinct().Select(id =>
                conferencia.TryGetValue(id, out var resultado) ? resultado.Status : "Indisponivel").ToList();
            var jaLancadas = selecao.Count(status => status == "Existente");
            if (jaLancadas == selecao.Count)
            {
                Aviso = $"Compras já lançadas na planilha: {jaLancadas}. Nenhuma duplicata foi criada.";
                return RedirectToPage(new { pessoa = selectedPerson, cartao = CartaoSelecionado });
            }
            if (selecao.Any(status => status != "NaoEncontrada"))
            {
                await CarregarAsync(cancellationToken);
                var revisar = selecao.Count(status => status is "Revisar" or "CartaoDivergente");
                var indisponiveis = selecao.Count - jaLancadas - revisar -
                    selecao.Count(status => status == "NaoEncontrada");
                Erro = $"A seleção mudou desde que a página foi aberta. Já lançadas: {jaLancadas}; " +
                    $"precisam de revisão: {revisar}; indisponíveis: {indisponiveis}. " +
                    "Nenhuma nova compra foi importada nesta tentativa. Atualize a página e selecione apenas as pendentes.";
                return Page();
            }
            var cardResponse = await api.GetAsync($"{apiUrl}Compra/GetCartoes", cancellationToken);
            cardResponse.EnsureSuccessStatusCode();
            var allowedCards = await cardResponse.Content.ReadFromJsonAsync<List<string>>(JsonOptions, cancellationToken) ?? new();
            var registeredCards = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var person in Selecionados.Where(available.ContainsKey)
                         .Select(id => available[id].Person).Where(person => person is "Camila" or "Diego").Distinct())
            {
                var expectedCard = CardFor(source, person);
                var registeredCard = allowedCards.FirstOrDefault(card =>
                    string.Equals(card?.Trim(), expectedCard, StringComparison.OrdinalIgnoreCase));
                if (registeredCard is null)
                {
                    await CarregarAsync(cancellationToken);
                    Erro = $"O cartão {expectedCard} não está cadastrado no financeiro. Nenhuma compra foi importada.";
                    return Page();
                }
                registeredCards[person] = registeredCard;
            }
            var imported = 0;
            var skipped = 0;
            var failed = 0;
            var rejeitadas = new List<string>();
            var comprasAmbiguas = available.Values.GroupBy(item => (
                    item.InstallmentDate.Date, item.Amount, item.Person,
                    item.InstallmentNumber, item.TotalInstallments))
                .Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(item => item.Id)).ToHashSet();

            foreach (var id in Selecionados.Distinct())
            {
                if (!available.TryGetValue(id, out var transaction)) { skipped++; continue; }
                var person = transaction.Person;
                if (person is not ("Camila" or "Diego")) { skipped++; continue; }
                var card = registeredCards[person];
                var firstDate = transaction.InstallmentDate;
                var remaining = transaction.TotalInstallments - transaction.InstallmentNumber + 1;
                if (remaining < 1) { skipped++; continue; }
                var purchase = new CompraModel
                {
                    Pessoa = person,
                    Descricao = transaction.Description,
                    ValorTotal = transaction.Amount * remaining,
                    Data = firstDate,
                    FormaPgto = "C",
                    TotalParcelas = transaction.TotalInstallments,
                    ParcelaInicial = transaction.InstallmentNumber,
                    Fonte = FonteFixa,
                    Cartao = card,
                    ImportacaoPluggy = true,
                    ExigirDescricaoNaConferencia = comprasAmbiguas.Contains(transaction.Id),
                    DataCompraOriginal = transaction.PurchaseDate
                };
                var category = Categorias.GetValueOrDefault(id);
                if (string.IsNullOrWhiteSpace(category))
                    category = conferencia[id].CategoriaSugerida;
                if (string.IsNullOrWhiteSpace(category)) category = "Outros";
                if (!PurchaseCategories.Options.Contains(category))
                {
                    failed++;
                    rejeitadas.Add($"{transaction.Description}: escolha uma categoria válida.");
                    continue;
                }
                purchase.Categoria = category;
                using var response = await api.PostAsJsonAsync($"{apiUrl}Compra/RegistrarCompra", purchase, cancellationToken);
                if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
                {
                    skipped++;
                    rejeitadas.Add($"{transaction.Description}: possível duplicata; confira a planilha antes de tentar novamente.");
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    failed++;
                    rejeitadas.Add($"{transaction.Description}: a API recusou o lançamento (HTTP {(int)response.StatusCode}).");
                    continue;
                }
                imported++;
            }

            var resumo = $"Importadas: {imported}. Ignoradas: {skipped}. Falhas: {failed}.";
            if (imported > 0) Aviso = resumo;
            if (imported == 0 || rejeitadas.Count > 0)
                AlertaImportacao = string.Join(" ", new[] { imported == 0 ? resumo : "Compras não importadas:" }
                    .Concat(rejeitadas));
            return RedirectToPage(new { pessoa = selectedPerson, cartao = CartaoSelecionado });
        }
        catch (Exception)
        {
            Erro = "Não foi possível concluir a importação. Confira a conexão com a Pluggy e tente novamente.";
            await CarregarAsync(cancellationToken);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostCorrigirAsync(CancellationToken cancellationToken)
    {
        if (!TrySelection(out var source, out var selectedPerson) ||
            string.IsNullOrWhiteSpace(Correcao.TransactionId) || Correcao.Linha < 2 ||
            string.IsNullOrWhiteSpace(Correcao.Compra) || !Correcao.Data.HasValue ||
            string.IsNullOrWhiteSpace(Correcao.Pessoa) || string.IsNullOrWhiteSpace(Correcao.Cartao) ||
            string.IsNullOrWhiteSpace(Correcao.FormaPgto) || string.IsNullOrWhiteSpace(Correcao.Fonte) ||
            !PurchaseCategories.Options.Contains(Correcao.Categoria) ||
            !decimal.TryParse(Correcao.Valor, NumberStyles.Number, CultureInfo.InvariantCulture, out var valor) ||
            valor <= 0)
        {
            Erro = "Preencha todos os dados da correção com valores válidos.";
            await CarregarAsync(cancellationToken);
            return Page();
        }

        try
        {
            var all = await _pluggy.ReadTransactionsAsync(source, cancellationToken);
            using var api = _httpClientFactory.CreateClient();
            var apiUrl = _configuration["UrlApi"] ?? throw new InvalidOperationException("API financeira não configurada.");
            var bill = await ResolveOpenBillAsync(api, apiUrl, all, source, selectedPerson, cancellationToken);
            var compras = bill is null ? new List<PluggyCardTransaction>() : ForOpenBill(all, bill)
                .Where(item => item.Person == selectedPerson).ToList();
            var compra = compras.SingleOrDefault(item => item.Id == Correcao.TransactionId);
            if (compra is null)
            {
                Erro = "Esta compra não está mais na fatura aberta. Nenhuma linha foi alterada.";
                await CarregarAsync(cancellationToken);
                return Page();
            }

            var conferencia = await ConferirAsync(api, apiUrl, compras, source, cancellationToken);
            if (conferencia is null || !conferencia.TryGetValue(compra.Id, out var resultado) ||
                resultado.Status is not ("Revisar" or "CartaoDivergente"))
            {
                Erro = "A conferência mudou. Atualize a página antes de corrigir a planilha.";
                await CarregarAsync(cancellationToken);
                return Page();
            }

            var candidatos = resultado.Candidatos ?? (resultado.Correspondente is { } unico
                ? new[] { unico } : Array.Empty<LancamentoConferencia>());
            var candidato = candidatos.SingleOrDefault(item => item.Linha == Correcao.Linha);
            if (candidato is null || string.IsNullOrWhiteSpace(candidato.IdLancamento))
            {
                Erro = "A linha escolhida não está mais entre as opções de revisão.";
                await CarregarAsync(cancellationToken);
                return Page();
            }

            if (Correcao.Data.Value.Date == candidato.Data.Date && valor == candidato.Valor &&
                string.Equals(Correcao.Compra.Trim(), candidato.Descricao, StringComparison.Ordinal) &&
                string.Equals(Correcao.Pessoa.Trim(), candidato.Pessoa, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Correcao.Cartao.Trim(), candidato.Cartao, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Correcao.FormaPgto.Trim(), candidato.FormaPgto, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Correcao.Fonte.Trim(), candidato.Fonte, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Correcao.Categoria, candidato.Categoria, StringComparison.OrdinalIgnoreCase))
            {
                var cultura = CultureInfo.GetCultureInfo("pt-BR");
                Erro = $"Nenhum campo foi alterado na linha {candidato.Linha}. A planilha continua com {candidato.Valor.ToString("C", cultura)} e a Pluggy informa {compra.Amount.ToString("C", cultura)}. Confira a fatura e mude o valor ou outro campo divergente antes de salvar.";
                await CarregarAsync(cancellationToken);
                return Page();
            }

            var request = new
            {
                candidato.Linha, candidato.IdLancamento, DataOriginal = candidato.Data,
                ValorOriginal = candidato.Valor, PessoaOriginal = candidato.Pessoa,
                CartaoOriginal = candidato.Cartao, ParcelaOriginal = candidato.Parcela,
                DescricaoOriginal = candidato.Descricao, Correcao.Compra, Valor = valor,
                Data = Correcao.Data.Value, Correcao.Pessoa, Correcao.Cartao,
                Correcao.FormaPgto, Correcao.Fonte, Correcao.Categoria
            };
            using var response = await api.PutAsJsonAsync($"{apiUrl}Compra/CorrigirRevisaoPluggy", request,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                Erro = response.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "A API financeira ainda precisa ser atualizada. Nenhuma linha foi alterada."
                    : await response.Content.ReadAsStringAsync(cancellationToken);
                await CarregarAsync(cancellationToken);
                return Page();
            }

            await CarregarAsync(cancellationToken);
            if (Conferencia.TryGetValue(compra.Id, out var atual) && atual.Status == "Existente")
            {
                Aviso = "Compra corrigida na planilha e conferência concluída.";
                return RedirectToPage(new { pessoa = selectedPerson, cartao = CartaoSelecionado });
            }
            Aviso = "Correção salva na planilha, mas esta compra ainda precisa de revisão. Confira os dados restantes.";
            return Page();
        }
        catch (Exception)
        {
            Erro = "Não foi possível confirmar o resultado da correção. Atualize a conferência antes de tentar novamente; a planilha pode já ter sido alterada.";
            await CarregarAsync(cancellationToken);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostAjustarMaioresAsync(CancellationToken cancellationToken)
    {
        if (!TrySelection(out _, out var selectedPerson))
        {
            Erro = "Escolha uma pessoa e um cartão válidos.";
            return Page();
        }
        await CarregarAsync(cancellationToken);
        if (!ConferenciaDisponivel)
        {
            Erro ??= "Não foi possível conferir a planilha. Nenhum valor foi alterado.";
            return Page();
        }
        var ajustes = AjustesMaiores.Select(item => new
        {
            item.Candidato.Linha, item.Candidato.IdLancamento,
            DataOriginal = item.Candidato.Data, ValorOriginal = item.Candidato.Valor,
            PessoaOriginal = item.Candidato.Pessoa, CartaoOriginal = item.Candidato.Cartao,
            ParcelaOriginal = item.Candidato.Parcela, DescricaoOriginal = item.Candidato.Descricao,
            ValorPluggy = item.Compra.Amount
        }).ToList();
        if (ajustes.Count == 0)
        {
            Aviso = "Não há valores maiores com correspondência única para ajustar. Valores menores foram ignorados.";
            return RedirectToPage(new { pessoa = selectedPerson, cartao = CartaoSelecionado });
        }
        try
        {
            using var api = _httpClientFactory.CreateClient();
            var apiUrl = _configuration["UrlApi"] ?? throw new InvalidOperationException("API financeira não configurada.");
            using var response = await api.PutAsJsonAsync($"{apiUrl}Compra/AjustarValoresMaioresPluggy",
                new { Ajustes = ajustes }, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                Erro = response.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "A API financeira ainda precisa ser atualizada. Nenhum valor foi alterado."
                    : await response.Content.ReadAsStringAsync(cancellationToken);
                return Page();
            }
            var resultado = await response.Content.ReadFromJsonAsync<ResultadoAjusteValores>(JsonOptions,
                cancellationToken);
            if (resultado is null) throw new JsonException("Resposta do ajuste inválida.");
            if (resultado.ComprasAtualizadas > 0)
                Aviso = $"Valores maiores corrigidos: {resultado.ComprasAtualizadas} compra(s), " +
                    $"{resultado.ParcelasAtualizadas} parcela(s). Valores menores não foram alterados.";
            if (resultado.ComprasParaRevisaoManual > 0)
                AlertaImportacao = $"{resultado.ComprasParaRevisaoManual} compra(s) com série incompleta ou " +
                    "parcelas de valores diferentes ficaram para revisão manual.";
            return RedirectToPage(new { pessoa = selectedPerson, cartao = CartaoSelecionado });
        }
        catch (Exception)
        {
            Erro = "Não foi possível confirmar o ajuste. Atualize a conferência antes de tentar novamente; a planilha pode já ter sido alterada.";
            return Page();
        }
    }

    private async Task CarregarAsync(CancellationToken cancellationToken)
    {
        if (!TrySelection(out var source, out var person))
        {
            Erro = "Escolha uma pessoa e um cartão válidos.";
            return;
        }
        if (!Configurado) return;
        try
        {
            var all = await _pluggy.ReadTransactionsAsync(source, cancellationToken);
            using var api = _httpClientFactory.CreateClient();
            var apiUrl = _configuration["UrlApi"] ?? throw new InvalidOperationException("API financeira não configurada.");
            var openBill = await ResolveOpenBillAsync(api, apiUrl, all, source, person, cancellationToken);
            if (openBill is null)
            {
                Erro = "Não foi possível identificar a fatura aberta pela Pluggy nem pelo fechamento da planilha. A importação está desabilitada.";
                return;
            }
            FaturaAberta = openBill.Month;
            FaturaCalculadaPelaPlanilha = openBill.FromConfig;
            Compras = ForOpenBill(all, openBill).Where(item => item.Person == person || item.Person.Length == 0)
                .OrderByDescending(item => item.InstallmentDate).ToList();
            Dictionary<string, ResultadoConferencia>? conferencia;
            try { conferencia = await ConferirAsync(api, apiUrl, Compras, source, cancellationToken); }
            catch (HttpRequestException) { conferencia = null; }
            catch (TaskCanceledException) { conferencia = null; }
            catch (JsonException) { conferencia = null; }
            if (conferencia is null)
            {
                Erro = "Não foi possível conferir com a planilha. A importação está desabilitada até a API financeira ser atualizada ou a conexão voltar.";
                return;
            }
            Conferencia = conferencia;
            ConferenciaDisponivel = true;
        }
        catch (Exception)
        {
            Erro = "Não foi possível consultar o cartão selecionado na Pluggy. Confira a conexão e tente novamente.";
        }
    }

    private bool TrySelection(out PluggyCardSource source, out string person)
    {
        person = Pessoa?.Trim() ?? "";
        if (Pessoa is not null || Cartao is not null)
        {
            source = Cartao?.Trim().ToLowerInvariant() switch
            {
                "itau" => PluggyCardSource.Itau,
                "bradesco" when person == "Camila" => PluggyCardSource.BradescoCamila,
                "bradesco" when person == "Diego" => PluggyCardSource.BradescoDiego,
                _ => (PluggyCardSource)(-1)
            };
            return person is "Camila" or "Diego" && Enum.IsDefined(source);
        }

        (source, person) = Origem?.ToLowerInvariant() switch
        {
            null or "itau" => (PluggyCardSource.Itau, "Camila"),
            "bradesco-camila" => (PluggyCardSource.BradescoCamila, "Camila"),
            "bradesco-diego" => (PluggyCardSource.BradescoDiego, "Diego"),
            _ => ((PluggyCardSource)(-1), "")
        };
        return Enum.IsDefined(source);
    }

    private static string CardFor(PluggyCardSource source, string person) => (source, person) switch
    {
        (PluggyCardSource.Itau, "Camila") => CartaoCamila,
        (PluggyCardSource.Itau, "Diego") => CartaoDiego,
        (PluggyCardSource.BradescoCamila, "Camila") => CartaoBradesco,
        (PluggyCardSource.BradescoDiego, "Diego") => CartaoBradesco,
        _ => throw new InvalidOperationException("A pessoa não corresponde à conexão do cartão.")
    };

    private sealed record OpenBill(string Month, DateTime? Start, DateTime? End, bool FromConfig);

    private sealed record CardPeriod(DateTime Inicio, DateTime Fim);

    private static IEnumerable<PluggyCardTransaction> ForOpenBill(
        IEnumerable<PluggyCardTransaction> transactions, OpenBill bill) =>
        transactions.Where(item => item.Status != "POSTED" &&
            (item.BillMonth == bill.Month ||
             string.IsNullOrEmpty(item.BillMonth) && bill.Start.HasValue && bill.End.HasValue &&
             item.InstallmentDate.Date >= bill.Start.Value.Date && item.InstallmentDate.Date <= bill.End.Value.Date));

    private static async Task<OpenBill?> ResolveOpenBillAsync(HttpClient api, string apiUrl,
        IReadOnlyList<PluggyCardTransaction> transactions, PluggyCardSource source, string person,
        CancellationToken cancellationToken)
    {
        var today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)).Date;
        var forecastMonth = PluggyCardService.FindOpenBillMonth(transactions, today);
        var card = CardFor(source, person);
        CardPeriod? period = null;
        try
        {
            foreach (var referenceMonth in new[] { today.AddMonths(-1), today })
            {
                var url = $"{apiUrl}Compra/PeriodoFatura?pessoa={Uri.EscapeDataString(person)}" +
                    $"&mesAno={Uri.EscapeDataString(referenceMonth.ToString("MM/yyyy", CultureInfo.InvariantCulture))}" +
                    $"&cartao={Uri.EscapeDataString(card)}";
                using var response = await api.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode) continue;
                var candidate = await response.Content.ReadFromJsonAsync<CardPeriod>(JsonOptions, cancellationToken);
                if (candidate is not null && today >= candidate.Inicio.Date && today <= candidate.Fim.Date)
                {
                    period = candidate;
                    break;
                }
            }
        }
        catch (HttpRequestException) { /* O mês previsto pela Pluggy ainda pode ser usado. */ }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (JsonException) { }

        var configuredMonth = period?.Fim.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var month = forecastMonth ?? configuredMonth;
        if (month is null) return null;
        return new OpenBill(month, month == configuredMonth ? period?.Inicio : null,
            month == configuredMonth ? period?.Fim : null, forecastMonth is null);
    }

    private static async Task<Dictionary<string, ResultadoConferencia>?> ConferirAsync(HttpClient api, string apiUrl,
        IEnumerable<PluggyCardTransaction> compras, PluggyCardSource source, CancellationToken cancellationToken)
    {
        var parcelas = compras.Where(compra => compra.Person.Length > 0).Select(compra => new
        {
            compra.Id,
            Data = compra.InstallmentDate,
            Valor = compra.Amount,
            Pessoa = compra.Person,
            Cartao = CardFor(source, compra.Person),
            Parcela = $"{compra.InstallmentNumber}/{compra.TotalInstallments}",
            Descricao = compra.Description,
            DataInformadaPluggy = compra.ReportedDate
        }).ToList();
        using var response = await api.PostAsJsonAsync($"{apiUrl}Compra/ConferirImportacaoPluggy", parcelas,
            cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        var resultados = await response.Content.ReadFromJsonAsync<List<ResultadoConferencia>>(JsonOptions, cancellationToken);
        if (resultados is null || resultados.Count != parcelas.Count ||
            resultados.Select(resultado => resultado.Id).Distinct().Count() != parcelas.Count)
            return null;
        return resultados.ToDictionary(resultado => resultado.Id);
    }

}
