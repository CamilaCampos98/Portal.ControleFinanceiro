using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.ControleFinanceiro.Models;
using System.Globalization;
using System.Text;
using System.Text.Json;
using static ResumoModel;

namespace Portal.ControleFinanceiro.Pages
{
    [Authorize]
    public class IndexModel : PageModel
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<IndexModel> _logger;

        public IndexModel(ILogger<IndexModel> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;
        }
        public string Mensagem { get; set; }

        public bool Sucesso { get; set; }
        public string? Erro { get; set; }

        public List<ResumoPessoaMesDTO>? ResumoGeral { get; set; }
        public string? PeriodoAtual { get; set; }
        public ResumoPeriodoDTO? ResumoAtual { get; set; }
        public List<UltimaCompraDTO> ComprasRecentes { get; set; } = new();
        public List<CategoryTotalDTO> GastosPorCategoria { get; set; } = new();
        public int CategoriasEstimadas { get; set; }

        public async Task OnGetAsync()
        {
            try
            {
                var urlApi = _configuration["UrlApi"];
                var url = $"{urlApi}Compra/ResumoGeral";

                using var httpClient = new HttpClient();
                var response = await httpClient.GetAsync(url);

                if (response.IsSuccessStatusCode)
                {
                    var content = await response.Content.ReadAsStringAsync();

                    var options = new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    };

                    ResumoGeral = JsonSerializer.Deserialize<List<ResumoPessoaMesDTO>>(content, options) ?? new();
                    Sucesso = true;
                    PeriodoAtual = PeriodoDisponivel(ResumoGeral, User.Identity?.Name, DateTime.Today);

                    try
                    {
                        await CarregarPeriodoEUltimaCompraAsync(httpClient, urlApi, options);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Não foi possível carregar os detalhes do período atual da tela inicial.");
                        Erro = "Os detalhes do período estão temporariamente indisponíveis. Os dados não foram alterados.";
                        ComprasRecentes = new List<UltimaCompraDTO>();
                    }
                }
                else
                {
                    var error = await response.Content.ReadAsStringAsync();
                    Mensagem = $"Erro ao buscar resumo: {error}";
                    ResumoGeral = new List<ResumoPessoaMesDTO>();
                }
            }
            catch (Exception ex)
            {
                Mensagem = $"Erro: {ex.Message}";
                ResumoGeral = new List<ResumoPessoaMesDTO>();
            }
        }

        private async Task CarregarPeriodoEUltimaCompraAsync(
            HttpClient httpClient,
            string? urlApi,
            JsonSerializerOptions options)
        {
            var usuarioLogado = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(usuarioLogado) || string.IsNullOrWhiteSpace(urlApi))
                return;

            try
            {
                PeriodoAtual = await ObterPeriodoAtualItauAsync(httpClient, urlApi, usuarioLogado) ?? PeriodoAtual;
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
            {
                _logger.LogWarning(exception, "Não foi possível consultar o fechamento do cartão Itaú; usando o período disponível.");
            }

            if (string.IsNullOrWhiteSpace(PeriodoAtual))
                return;

            var compras = new List<UltimaCompraDTO>();

            var url = $"{urlApi}Compra/ResumoPessoaPeriodo" +
                      $"?pessoa={Uri.EscapeDataString(usuarioLogado)}" +
                      $"&mesAno={Uri.EscapeDataString(PeriodoAtual)}";

            var response = await httpClient.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Resumo do período {Periodo} indisponível: HTTP {StatusCode}.",
                    PeriodoAtual, (int)response.StatusCode);
                return;
            }

            var json = await response.Content.ReadAsStringAsync();
            var resumo = JsonSerializer.Deserialize<ResumoPeriodoDTO>(json, options);
            ResumoAtual = resumo;

            if (resumo?.Compras == null)
                return;

            var categorias = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var compra in resumo.Compras)
            {
                if (!TryGetDecimal(compra, "Valor", out var valorCategoria) || valorCategoria <= 0) continue;
                if (!TryGetString(compra, "Categoria", out var categoria) || categoria is null)
                    categoria = "Outros";
                categorias[categoria] = categorias.GetValueOrDefault(categoria) + valorCategoria;
                if (TryGetString(compra, "CategoriaEstimada", out var estimada) && estimada == "True")
                    CategoriasEstimadas++;
            }
            GastosPorCategoria = categorias.OrderByDescending(item => item.Value)
                .Select(item => new CategoryTotalDTO(item.Key, item.Value)).ToList();

            foreach (var compra in resumo.Compras)
            {
                if (!TryGetString(compra, "Data", out var dataTexto) ||
                    !DateTime.TryParse(dataTexto, new CultureInfo("pt-BR"), DateTimeStyles.None, out var data))
                    continue;

                if (data.Date > DateTime.Today)
                    continue;

                TryGetString(compra, "Compra", out var descricao);
                TryGetString(compra, "Cartao", out var cartao);
                TryGetString(compra, "Parcela", out var parcela);
                TryGetString(compra, "FormaPgto", out var formaPagamento);
                TryGetString(compra, "IdLan", out var idLanTexto);
                TryGetDecimal(compra, "Valor", out var valor);
                long.TryParse(idLanTexto, out var idLan);

                compras.Add(new UltimaCompraDTO
                {
                    Pessoa = usuarioLogado,
                    Descricao = descricao ?? "-",
                    Cartao = cartao ?? "-",
                    Parcela = parcela,
                    FormaPagamento = formaPagamento ?? "-",
                    Data = data,
                    Valor = valor,
                    IdLan = idLan
                });
            }

            ComprasRecentes = compras
                .OrderByDescending(x => x.Data)
                .ThenByDescending(x => x.IdLan)
                .Take(6)
                .ToList();
        }

        private static DateTime ConverterPeriodo(string? periodo)
        {
            return DateTime.TryParseExact(
                periodo,
                "MM/yyyy",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var data)
                ? data
                : DateTime.MinValue;
        }

        private static string? PeriodoDisponivel(IEnumerable<ResumoPessoaMesDTO> resumos, string? pessoa,
            DateTime hoje)
        {
            if (string.IsNullOrWhiteSpace(pessoa)) return null;
            var inicioMes = new DateTime(hoje.Year, hoje.Month, 1);
            var periodos = resumos.Where(item => string.Equals(item.Pessoa, pessoa,
                    StringComparison.OrdinalIgnoreCase))
                .Select(item => new { item.MesAno, Data = ConverterPeriodo(item.MesAno) })
                .Where(item => item.Data != DateTime.MinValue)
                .OrderBy(item => item.Data).ToList();
            return periodos.LastOrDefault(item => item.Data <= inicioMes)?.MesAno ?? periodos.FirstOrDefault()?.MesAno;
        }

        private static async Task<string?> ObterPeriodoAtualItauAsync(
            HttpClient httpClient,
            string urlApi,
            string pessoa)
        {
            var hoje = DateTime.Today;
            var candidatos = new[] { hoje, hoje.AddMonths(-1) };

            foreach (var candidato in candidatos)
            {
                var mesAno = candidato.ToString("MM/yyyy", CultureInfo.InvariantCulture);
                var url = $"{urlApi}Compra/PeriodoFatura" +
                          $"?pessoa={Uri.EscapeDataString(pessoa)}" +
                          $"&mesAno={Uri.EscapeDataString(mesAno)}" +
                          $"&cartao=ITAU";

                var response = await httpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                    continue;

                var json = await response.Content.ReadAsStringAsync();
                var periodo = JsonSerializer.Deserialize<PeriodoFaturaDTO>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (periodo != null && hoje >= periodo.Inicio.Date && hoje <= periodo.Fim.Date)
                    return mesAno;
            }

            return null;
        }

        private static bool TryGetString(
            Dictionary<string, JsonElement> compra,
            string propriedade,
            out string? valor)
        {
            var item = compra.FirstOrDefault(x =>
                string.Equals(x.Key, propriedade, StringComparison.OrdinalIgnoreCase));

            valor = item.Key == null ? null : item.Value.ToString();
            return !string.IsNullOrWhiteSpace(valor);
        }

        private static bool TryGetDecimal(
            Dictionary<string, JsonElement> compra,
            string propriedade,
            out decimal valor)
        {
            var item = compra.FirstOrDefault(x =>
                string.Equals(x.Key, propriedade, StringComparison.OrdinalIgnoreCase));

            if (item.Key != null && item.Value.ValueKind == JsonValueKind.Number && item.Value.TryGetDecimal(out valor))
                return true;

            return decimal.TryParse(
                item.Value.ToString(),
                NumberStyles.Any,
                new CultureInfo("pt-BR"),
                out valor);
        }

        public class ResumoPessoaMesDTO
        {
            public string Pessoa { get; set; }
            public string MesAno { get; set; } // Ex: "07/2025"
            public decimal SaldoRestante { get; set; }
            public decimal ValorGuardado { get; set; }

        }

        public sealed class ResumoPeriodoDTO
        {
            public string Pessoa { get; set; } = string.Empty;
            public string Periodo { get; set; } = string.Empty;
            public decimal Salario { get; set; }
            public decimal Extras { get; set; }
            public decimal GastosFixos { get; set; }
            public decimal ValorGuardado { get; set; }
            public decimal TotalGasto { get; set; }
            public decimal SaldoRestante { get; set; }
            public List<Dictionary<string, JsonElement>> Compras { get; set; } = new();
            public Dictionary<string, decimal> ResumoPorCartao { get; set; } = new();
        }

        private sealed class PeriodoFaturaDTO
        {
            public DateTime Inicio { get; set; }
            public DateTime Fim { get; set; }
        }

        public sealed class UltimaCompraDTO
        {
            public string Pessoa { get; set; } = string.Empty;
            public string Descricao { get; set; } = string.Empty;
            public string Cartao { get; set; } = string.Empty;
            public string? Parcela { get; set; }
            public string FormaPagamento { get; set; } = string.Empty;
            public DateTime Data { get; set; }
            public decimal Valor { get; set; }
            public long IdLan { get; set; }
        }

        public sealed record CategoryTotalDTO(string Categoria, decimal Valor);

    }
}
