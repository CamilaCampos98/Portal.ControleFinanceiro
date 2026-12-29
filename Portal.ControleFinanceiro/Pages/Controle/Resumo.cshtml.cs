using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.ControleFinanceiro.Models;
using Portal.ControleFinanceiro.Models.Response;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using static Fixos;
using static ResumoModel;
using static System.Runtime.InteropServices.JavaScript.JSType;

[Authorize]
public class ResumoModel : PageModel
{
    private readonly IConfiguration _configuration;

    public ResumoModel(IConfiguration configuration)
    {
        _configuration = configuration;
    }
    public bool Sucesso { get; set; }
    public string? Mensagem { get; set; }
    public string? UrlApi => _configuration["UrlApi"];
    public bool AbrirModalNovaCompra { get; set; }
    public string? ErroNovaCompra { get; set; }

    public int PaginaAtual { get; set; } = 1;
    public int TotalPaginas { get; set; }
    public int ItensPorPagina { get; set; } = 20;

    [BindProperty]
    public FiltroResumo Filtro { get; set; }

    public ResultadoResumo Resumo { get; set; }
    public FechamentoFeriasPreview? FechamentoFerias { get; set; }
    [BindProperty]
    public EditarCompraRequest Compra { get; set; } = new();
    [BindProperty]
    public CompraInputModel NovaCompra { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(int pagina = 1, string? pessoa = null, string? periodo = null)
    {
        PaginaAtual = pagina;

        if (!string.IsNullOrWhiteSpace(pessoa) && !string.IsNullOrWhiteSpace(periodo))
        {
            Filtro = new FiltroResumo
            {
                Pessoa = pessoa,
                Periodo = periodo
            };
            Resumo = await ObterResumoAsync(Filtro);
        }
        else
        {
            var resumoJson = HttpContext.Session.GetString("ResumoJson");
            Resumo = resumoJson != null ? JsonSerializer.Deserialize<ResultadoResumo>(resumoJson) : null;
        }

        OrdenarEPaginarCompras();
        await CarregarFechamentoFeriasAsync();

        return Page();

    }

    public async Task<IActionResult> OnGetCartoesAsync()
    {
        try
        {
            using var httpClient = new HttpClient();
            var response = await httpClient.GetAsync($"{UrlApi}Compra/GetCartoes");
            var content = await response.Content.ReadAsStringAsync();

            return new ContentResult
            {
                Content = content,
                ContentType = "application/json",
                StatusCode = (int)response.StatusCode
            };
        }
        catch
        {
            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    public async Task OnPostAsync()
    {
        Resumo = await ObterResumoAsync(Filtro);

        if (!Sucesso)
        {
            Resumo.Compras = new List<Dictionary<string, object>>();
            Mensagem = $"Erro ao obter resumo: {Mensagem}";
            return;
        }

        OrdenarEPaginarCompras();
        await CarregarFechamentoFeriasAsync();
    }

    public async Task<IActionResult> OnPostFecharPeriodoFeriasAsync(string pessoa, string periodo,
        decimal saldoEsperado, decimal reducaoEsperada, List<string>? cartoesConferidos)
    {
        Filtro = new FiltroResumo { Pessoa = pessoa, Periodo = periodo };
        try
        {
            using var client = new HttpClient();
            var response = await client.PostAsJsonAsync($"{UrlApi}Compra/Ferias/FechamentoPeriodo", new
            {
                Person = pessoa, Period = periodo, ExpectedBalance = saldoEsperado,
                ExpectedReduction = reducaoEsperada, ReviewedCards = cartoesConferidos ?? new List<string>()
            });
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                using var json = JsonDocument.Parse(body);
                Mensagem = json.RootElement.TryGetProperty("message", out var detail)
                    ? detail.GetString() : "Não foi possível fechar o período. Atualize o resumo e tente novamente.";
                Sucesso = false;
            }
            else
            {
                Mensagem = "Período fechado. O Guardado foi ajustado, se necessário.";
                Sucesso = true;
            }
        }
        catch (Exception)
        {
            Mensagem = "Não foi possível acessar o fechamento. Tente novamente mais tarde.";
            Sucesso = false;
        }
        var fechamentoSucesso = Sucesso;
        Resumo = await ObterResumoAsync(Filtro);
        Sucesso = fechamentoSucesso;
        OrdenarEPaginarCompras();
        await CarregarFechamentoFeriasAsync();
        return Page();
    }

    private async Task CarregarFechamentoFeriasAsync()
    {
        if (Resumo == null || string.IsNullOrWhiteSpace(Resumo.Pessoa) ||
            string.IsNullOrWhiteSpace(Resumo.Periodo)) return;
        try
        {
            using var client = new HttpClient();
            var pessoa = Uri.EscapeDataString(Resumo.Pessoa);
            var periodo = Uri.EscapeDataString(Resumo.Periodo);
            var response = await client.GetAsync($"{UrlApi}Compra/Ferias/FechamentoPeriodo?pessoa={pessoa}&periodo={periodo}");
            if (response.IsSuccessStatusCode)
                FechamentoFerias = await response.Content.ReadFromJsonAsync<FechamentoFeriasPreview>();
        }
        catch { /* O resumo continua disponível se a prévia de férias falhar. */ }
    }

    public sealed class FechamentoFeriasPreview
    {
        public bool HasPlannedVacation { get; set; }
        public bool HasGuardado { get; set; }
        public bool IsClosed { get; set; }
        public bool CanClose { get; set; }
        public decimal CurrentBalance { get; set; }
        public decimal ReductionNeeded { get; set; }
        public decimal AvailableGuardado { get; set; }
        public decimal ProjectedBalance { get; set; }
        public decimal TripReserveShortfall { get; set; }
        public decimal IncomeReserveShortfall { get; set; }
        public List<CartaoParaConferir> CardsToReview { get; set; } = new();
        public string? Message { get; set; }
    }

    public sealed class CartaoParaConferir
    {
        public string Name { get; set; } = string.Empty;
        public DateTime? ClosingDate { get; set; }
    }

    private void OrdenarEPaginarCompras()
    {
        if (Resumo?.Compras == null || Resumo.Compras.Count == 0)
        {
            TotalPaginas = 0;
            return;
        }

        TotalPaginas = (int)Math.Ceiling(Resumo.Compras.Count / (double)ItensPorPagina);
        PaginaAtual = Math.Clamp(PaginaAtual, 1, TotalPaginas);
        var hoje = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")).Date;

        Resumo.Compras = Resumo.Compras
            .Select((compra, indice) => new
            {
                Compra = compra,
                Data = ObterDataCompra(compra),
                Id = ObterIdLancamento(compra),
                IndiceOriginal = indice
            })
            // Compras já ocorridas primeiro, da mais recente à mais antiga;
            // parcelas com data futura vêm depois, na ordem em que acontecerão.
            .OrderBy(item => item.Data.Date > hoje)
            .ThenBy(item => item.Data.Date > hoje ? item.Data.Ticks : -item.Data.Ticks)
            .ThenByDescending(item => item.Id)
            .ThenBy(item => item.IndiceOriginal)
            .Skip((PaginaAtual - 1) * ItensPorPagina)
            .Take(ItensPorPagina)
            .Select(item => item.Compra)
            .ToList();
    }

    private static DateTime ObterDataCompra(Dictionary<string, object> compra)
    {
        if (!compra.TryGetValue("Data", out var valor) || valor == null)
            return DateTime.MinValue;

        if (valor is DateTime data)
            return data;

        if (valor is JsonElement json)
        {
            if (json.ValueKind == JsonValueKind.String && json.TryGetDateTime(out data))
                return data;

            valor = json.ValueKind == JsonValueKind.String ? json.GetString() : json.ToString();
        }

        var texto = valor?.ToString();
        var formatos = new[]
        {
            "dd/MM/yyyy",
            "d/M/yyyy",
            "yyyy-MM-dd",
            "yyyy-MM-dd'T'HH:mm:ss",
            "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"
        };

        if (DateTime.TryParseExact(
                texto,
                formatos,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.RoundtripKind,
                out data))
        {
            return data;
        }

        return DateTime.TryParse(texto, new CultureInfo("pt-BR"), DateTimeStyles.AllowWhiteSpaces, out data)
            ? data
            : DateTime.MinValue;
    }

    private static long ObterIdLancamento(Dictionary<string, object> compra)
    {
        if (!compra.TryGetValue("IdLan", out var valor) || valor == null)
            return long.MinValue;

        var texto = valor is JsonElement json ? json.ToString() : valor.ToString();
        return long.TryParse(texto, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            ? id
            : long.MinValue;
    }

    private async Task<ResultadoResumo> ObterResumoAsync(FiltroResumo filtro)
    {
        try
        {
            var urlApi = _configuration["UrlApi"];
            var pessoaParam = Uri.EscapeDataString(filtro.Pessoa ?? string.Empty);
            var mesAnoParam = Uri.EscapeDataString(filtro.Periodo ?? string.Empty);
            var url = $"{urlApi}Compra/ResumoPessoaPeriodo?pessoa={pessoaParam}&mesAno={mesAnoParam}";

            using var httpClient = new HttpClient();

            var response = await httpClient.GetAsync(url);

            if (response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync();

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };

                var resultado = JsonSerializer.Deserialize<ResultadoResumo>(content, options);

                if (resultado == null)
                    return new ResultadoResumo();

                // Calcula saldo crítico no front
                var totalComExtras = resultado.Salario + resultado.Extras;
                var saldoCritico = resultado.SaldoRestante < (0.2m * totalComExtras);

                // Atualiza propriedades importantes antes de retornar
                resultado.SaldoCritico = saldoCritico;

                Sucesso = true;
                HttpContext.Session.SetString("ResumoJson", JsonSerializer.Serialize(resultado));

                return resultado;
            }
            else
            {
                var error = await response.Content.ReadAsStringAsync();
                Mensagem = $"Erro ao buscar resumo: {error}";

                return new ResultadoResumo();
            }
        }
        catch (Exception ex)
        {
            Mensagem = $"Erro: {ex.Message}";
            return new ResultadoResumo();
        }
    }

    public async Task<IActionResult> OnPostEditarAsync()
    {
        using var httpClient = new HttpClient();

        var urlApi = _configuration["UrlApi"];
        var url = $"{urlApi}Compra/EditarCompra";

        Compra.Parcela = Compra.Parcela ?? "";

        var json = JsonSerializer.Serialize(Compra, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await httpClient.PutAsync(url, content);

        if (response.IsSuccessStatusCode)
        {
            var retornoJson = await response.Content.ReadAsStringAsync();
            using var retorno = JsonDocument.Parse(retornoJson);
            var periodoCalculado = retorno.RootElement.TryGetProperty("mesAno", out var mesAnoJson)
                ? mesAnoJson.GetString()
                : null;

            Mensagem = "Compra atualizada com sucesso.";
            Sucesso = true;
            return RedirectToPage("./Resumo", new
            {
                pagina = 1,
                pessoa = Compra.Pessoa,
                periodo = string.IsNullOrWhiteSpace(periodoCalculado) ? Compra.MesAno : periodoCalculado
            });
        }
        else
        {
            var erro = await response.Content.ReadAsStringAsync();
            Mensagem = $"Erro ao editar: {erro}";
            return Page();
        }
    }


    public async Task<IActionResult> OnPostExcluirAsync(string Id, string MesAno)
    {
        using var httpClient = new HttpClient();
        var urlApi = _configuration["UrlApi"];
        var url = $"{urlApi}Compra/DeletarPorId";

        var payload = new
        {
            Id = Id,
            NomeBase = "Controle"
        };

        var json = JsonSerializer.Serialize(payload);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await httpClient.PostAsync(url, content);

        var responseContent = await response.Content.ReadAsStringAsync();

        if (response.IsSuccessStatusCode)
        {
            Sucesso = true;
            Mensagem = "✔️ Lançamento excluído com sucesso.";
            RemoverCompraDaSessao(Id);
        }
        else
        {
            Mensagem = $"❌ Erro ao excluir lançamento.";
        }

        return RedirectToPage("./Resumo");
    }

    public async Task<IActionResult> OnPostRegistrarCompraAsync()
    {
        var resumoJson = HttpContext.Session.GetString("ResumoJson");
        var resumoAtual = string.IsNullOrWhiteSpace(resumoJson)
            ? null
            : JsonSerializer.Deserialize<ResultadoResumo>(resumoJson);

        if (resumoAtual == null || string.IsNullOrWhiteSpace(resumoAtual.Pessoa) || string.IsNullOrWhiteSpace(resumoAtual.Periodo))
        {
            Mensagem = "Pesquise um resumo antes de registrar uma compra.";
            return Page();
        }

        NovaCompra.Pessoa = resumoAtual.Pessoa;
        Filtro = new FiltroResumo { Pessoa = resumoAtual.Pessoa, Periodo = resumoAtual.Periodo };

        ModelState.Clear();
        if (string.IsNullOrWhiteSpace(NovaCompra.Descricao))
            ModelState.AddModelError("NovaCompra.Descricao", "Informe a descrição.");
        if (!NovaCompra.ValorTotal.HasValue || NovaCompra.ValorTotal <= 0)
            ModelState.AddModelError("NovaCompra.ValorTotal", "Informe um valor maior que zero.");
        if (NovaCompra.Data == default)
            ModelState.AddModelError("NovaCompra.Data", "Informe a data da compra.");
        if (string.IsNullOrWhiteSpace(NovaCompra.FormaPgto))
            ModelState.AddModelError("NovaCompra.FormaPgto", "Selecione a forma de pagamento.");
        if (NovaCompra.TotalParcelas < 1)
            ModelState.AddModelError("NovaCompra.TotalParcelas", "Informe pelo menos uma parcela.");
        if (string.IsNullOrWhiteSpace(NovaCompra.Fonte))
            ModelState.AddModelError("NovaCompra.Fonte", "Informe a fonte.");
        if (NovaCompra.FormaPgto == "C" && string.IsNullOrWhiteSpace(NovaCompra.Cartao))
            ModelState.AddModelError("NovaCompra.Cartao", "Selecione o cartão.");
        if (!string.IsNullOrWhiteSpace(NovaCompra.Categoria) && !PurchaseCategories.Options.Contains(NovaCompra.Categoria))
            ModelState.AddModelError("NovaCompra.Categoria", "Selecione uma categoria válida.");

        if (!ModelState.IsValid)
        {
            Resumo = resumoAtual;
            AbrirModalNovaCompra = true;
            ErroNovaCompra = "Revise os campos destacados antes de continuar.";
            return Page();
        }

        try
        {
            using var httpClient = new HttpClient();
            var payload = new CompraModel
            {
                Pessoa = resumoAtual.Pessoa,
                Descricao = NovaCompra.Descricao,
                ValorTotal = NovaCompra.ValorTotal.Value,
                Data = NovaCompra.Data,
                FormaPgto = NovaCompra.FormaPgto,
                TotalParcelas = NovaCompra.TotalParcelas,
                Fonte = NovaCompra.Fonte,
                Cartao = NovaCompra.FormaPgto == "C" ? NovaCompra.Cartao : string.Empty,
                Categoria = NovaCompra.Categoria
            };

            var json = JsonSerializer.Serialize(payload);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await httpClient.PostAsync($"{UrlApi}Compra/RegistrarCompra", content);

            if (!response.IsSuccessStatusCode)
            {
                Resumo = resumoAtual;
                AbrirModalNovaCompra = true;
                ErroNovaCompra = await response.Content.ReadAsStringAsync();
                return Page();
            }

            var retornoJson = await response.Content.ReadAsStringAsync();
            var retorno = JsonSerializer.Deserialize<CompraResponseModel>(retornoJson);
            var periodoRegistrado = string.IsNullOrWhiteSpace(retorno?.mesAno)
                ? resumoAtual.Periodo
                : retorno.mesAno;

            Filtro = new FiltroResumo
            {
                Pessoa = resumoAtual.Pessoa,
                Periodo = periodoRegistrado
            };
            Resumo = await ObterResumoAsync(Filtro);
            Sucesso = true;
            Mensagem = periodoRegistrado == resumoAtual.Periodo
                ? "Compra registrada com sucesso."
                : $"Compra registrada com sucesso na fatura {periodoRegistrado}.";
            NovaCompra = new CompraInputModel();
            return Page();
        }
        catch (Exception ex)
        {
            Resumo = resumoAtual;
            AbrirModalNovaCompra = true;
            ErroNovaCompra = $"Erro ao registrar compra: {ex.Message}";
            return Page();
        }
    }
    public IActionResult OnPostLimparSessao()
    {
        HttpContext.Session.Remove("ResumoJson");
        return RedirectToPage(); // Redireciona para a primeira página limpa
    }

    private void RemoverCompraDaSessao(string id)
    {
        var resumoJson = HttpContext.Session.GetString("ResumoJson");
        if (string.IsNullOrWhiteSpace(resumoJson))
            return;

        var resumo = JsonSerializer.Deserialize<ResultadoResumo>(resumoJson);
        if (resumo?.Compras == null)
            return;

        resumo.Compras = resumo.Compras
            .Where(compra => !compra.TryGetValue("IdLan", out var idLan) || idLan?.ToString() != id)
            .ToList();

        HttpContext.Session.SetString("ResumoJson", JsonSerializer.Serialize(resumo));
    }


    #region classes
    public class EditarCompraRequest
    {
        public string IdLan { get; set; } = string.Empty;
        public string Compra { get; set; } = string.Empty;
        public decimal Valor { get; set; }
        public string FormaPgto { get; set; } = string.Empty;
        public string Cartao { get; set; } = string.Empty;
        public DateTime? Data { get; set; }

        public string Parcela { get; set; } = string.Empty;  // se quiser editar
        public string MesAno { get; set; } = string.Empty;   // se quiser editar
        public string Fonte { get; set; } = string.Empty;    // se quiser editar

        public string Pessoa { get; set; } = string.Empty;   // só se precisar mesmo
    }

    public class FiltroResumo
    {
        public string Pessoa { get; set; }
        public string Periodo { get; set; }
    }

    public class ResultadoResumo
    {
        public string Pessoa { get; set; }
        public string Periodo { get; set; }
        public decimal Salario { get; set; }
        public decimal ReceitaNaoFaturadaFerias { get; set; }
        public decimal CoberturaDiasSemFaturamento { get; set; }
        public decimal Extras { get; set; }
        public decimal TotalGasto { get; set; }
        public decimal GastosFixos { get; set; }
        public decimal ValorGuardado { get; set; }
        public decimal SaldoRestante { get; set; }
        public bool SaldoCritico { get; set; }
        public List<Dictionary<string, object>> Compras { get; set; }
        public Dictionary<string, decimal> ResumoPorCartao { get; set; }
        public List<CartaoTipoResumo> ResumoPorCartaoTipo { get; set; } = new();
    }



    public class CartaoTipoResumo
    {
        public string? Cartao { get; set; }
        public string? Tipo { get; set; }
        public decimal Valor { get; set; }
    }
    public class DeletarPorIdModel
    {
        public string Id { get; set; }
        public string NomeBase { get; set; }
    }

    #endregion
}
