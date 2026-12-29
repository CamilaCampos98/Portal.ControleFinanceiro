using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.ControleFinanceiro.Models;
using Portal.ControleFinanceiro.Models.Response;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection.Metadata;
using System.Text;
using System.Text.Json;

namespace Portal.ControleFinanceiro.Pages.Controle
{
    [Authorize]
    public class RegistrarCompraModel : PageModel
    {
        private readonly IConfiguration _configuration;

        public RegistrarCompraModel(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        [BindProperty]
        public CompraInputModel Input { get; set; } = new();

        [BindProperty]
        public IFormFile? ArquivoCsv { get; set; }

        [BindProperty]
        public string? CartaoImportacao { get; set; }

        [BindProperty]
        public string? PessoaImportacao { get; set; }

        [BindProperty]
        public string CsvGerado { get; set; }

        [BindProperty]
        public string MesFatura { get; set; }
        public string UrlApi { get; set; }

        public bool Sucesso { get; set; }
        public string? Erro { get; set; }
        public int ResultadoId { get; set; }
        public string? Mensagem { get; set; }
        public void OnGet()
        {
            UrlApi = _configuration["UrlApi"];
            Input.Pessoa = User.Identity?.Name ?? string.Empty;
        }

        public async Task<IActionResult> OnGetCartoesAsync()
        {
            try
            {
                using var httpClient = new HttpClient();
                var response = await httpClient.GetAsync($"{_configuration["UrlApi"]}Compra/GetCartoes");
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

        public async Task<IActionResult> OnGetPeriodoFaturaAsync(string pessoa, string mesAno, string cartao)
        {
            if (string.IsNullOrWhiteSpace(pessoa) || string.IsNullOrWhiteSpace(cartao) ||
                !DateTime.TryParseExact(mesAno, "MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                return BadRequest(new { mensagem = "Informe pessoa, cartão e mês da fatura." });

            try
            {
                using var httpClient = new HttpClient();
                var url = $"{_configuration["UrlApi"]}Compra/PeriodoFatura" +
                          $"?pessoa={Uri.EscapeDataString(pessoa)}" +
                          $"&mesAno={Uri.EscapeDataString(mesAno)}" +
                          $"&cartao={Uri.EscapeDataString(cartao)}";
                var response = await httpClient.GetAsync(url);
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
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    mensagem = "Não foi possível consultar o período da fatura na API."
                });
            }
        }

        public async Task<IActionResult> OnGetComprasExistentesAsync(string pessoa)
        {
            if (string.IsNullOrWhiteSpace(pessoa))
                return BadRequest(new { mensagem = "Informe a pessoa para conferir as compras." });

            try
            {
                using var httpClient = new HttpClient();
                var url = $"{_configuration["UrlApi"]}Compra/GetCompras?pessoa={Uri.EscapeDataString(pessoa)}";
                var response = await httpClient.GetAsync(url);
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
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    mensagem = "Não foi possível consultar as compras existentes na API."
                });
            }
        }

        public async Task<IActionResult> OnGetPeriodoCompraAsync(DateTime data, string pessoa, string cartao)
        {
            if (data == default || string.IsNullOrWhiteSpace(pessoa) || string.IsNullOrWhiteSpace(cartao))
                return BadRequest(new { mensagem = "Informe data, pessoa e cartão para calcular o período." });

            try
            {
                using var httpClient = new HttpClient();
                var urlApi = _configuration["UrlApi"];

                foreach (var deslocamento in new[] { 0, -1, 1 })
                {
                    var mesReferencia = new DateTime(data.Year, data.Month, 1).AddMonths(deslocamento);
                    var mesAno = mesReferencia.ToString("MM/yyyy", CultureInfo.InvariantCulture);
                    var url = $"{urlApi}Compra/PeriodoFatura" +
                              $"?pessoa={Uri.EscapeDataString(pessoa)}" +
                              $"&mesAno={Uri.EscapeDataString(mesAno)}" +
                              $"&cartao={Uri.EscapeDataString(cartao)}";

                    var response = await httpClient.GetAsync(url);
                    if (!response.IsSuccessStatusCode)
                        continue;

                    var json = await response.Content.ReadAsStringAsync();
                    var periodo = JsonSerializer.Deserialize<PeriodoFaturaDto>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });

                    if (periodo != null && data.Date >= periodo.Inicio.Date && data.Date <= periodo.Fim.Date)
                    {
                        return new JsonResult(new
                        {
                            mesAno,
                            inicio = periodo.Inicio.ToString("dd/MM/yyyy"),
                            fim = periodo.Fim.ToString("dd/MM/yyyy")
                        });
                    }
                }

                return BadRequest(new { mensagem = "Não foi possível identificar o período dessa compra." });
            }
            catch
            {
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    mensagem = "Não foi possível consultar o período da compra na API."
                });
            }
        }

        public async Task<IActionResult> OnPostRegistrarAsync()
        {
            try
            {
                UrlApi = _configuration["UrlApi"];

                ModelState.Clear();
                if (string.IsNullOrWhiteSpace(Input.Pessoa)) ModelState.AddModelError("Input.Pessoa", "Informe a pessoa.");
                if (string.IsNullOrWhiteSpace(Input.Descricao)) ModelState.AddModelError("Input.Descricao", "Informe a descrição.");
                if (!Input.ValorTotal.HasValue || Input.ValorTotal <= 0) ModelState.AddModelError("Input.ValorTotal", "Informe um valor maior que zero.");
                if (Input.Data == default) ModelState.AddModelError("Input.Data", "Informe a data.");
                if (string.IsNullOrWhiteSpace(Input.Fonte)) ModelState.AddModelError("Input.Fonte", "Informe a fonte.");
                if (Input.TotalParcelas < 1) ModelState.AddModelError("Input.TotalParcelas", "Informe pelo menos uma parcela.");
                if (!string.IsNullOrWhiteSpace(Input.Categoria) && !PurchaseCategories.Options.Contains(Input.Categoria))
                    ModelState.AddModelError("Input.Categoria", "Selecione uma categoria válida.");
                if (Input.FormaPgto == "C" && string.IsNullOrWhiteSpace(Input.Cartao)) ModelState.AddModelError("Input.Cartao", "Selecione o cartão.");

                if (!ModelState.IsValid)
                {
                    Mensagem = "Revise os campos destacados antes de continuar.";
                    return Page();
                }

                using (var httpClient = new HttpClient())
                {
                    var urlApi = _configuration["UrlApi"];
                    var url = $"{urlApi}Compra/RegistrarCompra";

                    // Monta o objeto que será enviado para a API
                    var compra = new CompraModel
                    {
                        Pessoa = Input.Pessoa,
                        Descricao = Input.Descricao,
                        ValorTotal = Convert.ToDecimal(Input.ValorTotal),
                        Data = Input.Data,
                        FormaPgto = Input.FormaPgto,
                        TotalParcelas = Input.TotalParcelas,
                        Fonte = Input.Fonte,
                        Cartao = Input.Cartao,
                        Categoria = Input.Categoria
                    };

                    var json = JsonSerializer.Serialize(compra);
                    var content = new StringContent(json, Encoding.UTF8, "application/json");

                    var response = await httpClient.PostAsync(url, content);

                    if (response.IsSuccessStatusCode)
                    {
                        // Se desejar capturar um retorno da API (como ID, mensagem, etc)
                        var retorno = await response.Content.ReadAsStringAsync();
                        ResultadoId = JsonSerializer.Deserialize<CompraResponseModel>(retorno).id;

                        Sucesso = true;
                        Mensagem = "Compra registrada com sucesso!";
                        Input = new CompraInputModel { Pessoa = User.Identity?.Name ?? string.Empty };
                    }
                    else
                    {
                        var errorContent = await response.Content.ReadAsStringAsync();
                        Mensagem = $"{errorContent}";
                    }
                }

                return Page();
            }
            catch (Exception ex)
            {
                Erro = $"Erro: {ex.Message}";
                return Page();
            }
        }

        public async Task<IActionResult> OnPostImportarFaturaAsync()
        {
            var urlApi = _configuration["UrlApi"];
            UrlApi = urlApi;

            if (CsvGerado == null || CsvGerado.Length == 0)
            {
                Mensagem = "Arquivo CSV não informado.";
                Sucesso = false;
                return Page();
            }

            if (string.IsNullOrWhiteSpace(CartaoImportacao))
            {
                Mensagem = "Selecione o cartão para importação.";
                Sucesso = false;
                return Page();
            }

            if (string.IsNullOrWhiteSpace(PessoaImportacao))
            {
                Mensagem = "Selecione a pessoa para importação.";
                Sucesso = false;
                return Page();
            }

            var mesAnoApi = DateTime.ParseExact(
                                                     MesFatura,
                                                     "yyyy-MM",
                                                     CultureInfo.InvariantCulture
                                                 ).ToString("MM/yyyy");

            using var httpClient = new HttpClient();

            var urlPeriodo =
                $"{urlApi}Compra/PeriodoFatura" +
                $"?pessoa={Uri.EscapeDataString(PessoaImportacao)}" +
                $"&mesAno={Uri.EscapeDataString(mesAnoApi)}" +
                $"&cartao={Uri.EscapeDataString(CartaoImportacao)}";

            var responsePeriodo = await httpClient.GetAsync(urlPeriodo);

            if (!responsePeriodo.IsSuccessStatusCode)
            {
                Mensagem = "Erro ao obter período da fatura pela API.";
                Sucesso = false;
                return Page();
            }

            var jsonPeriodo = await responsePeriodo.Content.ReadAsStringAsync();

            var periodo =
                JsonSerializer.Deserialize<PeriodoFaturaDto>(
                    jsonPeriodo,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
                );

            if (periodo == null)
            {
                Mensagem = "Retorno inválido da API de período da fatura.";
                Sucesso = false;
                return Page();
            }

            var inicioFatura = periodo.Inicio;
            var fimFatura = periodo.Fim;


            // ----------------------------------------------------
            // 👉 busca as compras já existentes via API
            // (Pessoa + Data + Valor)  => chave
            // ----------------------------------------------------
            var urlGetCompras = $"{urlApi}Compra/GetCompras?pessoa={Uri.EscapeDataString(PessoaImportacao)}";

            var responseGet = await httpClient.GetAsync(urlGetCompras);

            if (!responseGet.IsSuccessStatusCode)
            {
                Mensagem = "Erro ao buscar compras existentes na API.";
                Sucesso = false;
                return Page();
            }

            var jsonGet = await responseGet.Content.ReadAsStringAsync();

            var comprasExistentes =
                JsonSerializer.Deserialize<HashSet<string>>(jsonGet)
                ?? new HashSet<string>();

            int totalImportadas = 0;
            int totalIgnoradas = 0;
            int totalDuplicidadeParcelada = 0;

            var erros = new StringBuilder();

            using var reader = new StringReader(CsvGerado);

            // pula cabeçalho
            await reader.ReadLineAsync();

            var urlPost = $"{urlApi}Compra/RegistrarCompra";

            string? linha;

            while ((linha = await reader.ReadLineAsync()) != null)
            {
                if (string.IsNullOrWhiteSpace(linha))
                    continue;

                var colunas = ParseCsvLine(linha);

                if (colunas.Length < 3)
                {
                    erros.AppendLine($"Linha inválida: {linha}");
                    continue;
                }

                if (!DateTime.TryParse(colunas[0], out var dataCsv))
                {
                    erros.AppendLine($"Data inválida: {linha}");
                    continue;
                }

                var valorTexto = colunas[2].Replace(" ", "");

                if (!decimal.TryParse(
                        valorTexto,
                        NumberStyles.Any,
                        CultureInfo.InvariantCulture,
                        out var valor))
                {
                    erros.AppendLine($"Valor inválido: {linha}");
                    continue;
                }

                var descricao = colunas[1].Trim();
                var parcelaAtual = ParseIntColumn(colunas, 3, 1);
                var totalParcelas = ParseIntColumn(colunas, 4, 1);

                if (totalParcelas < 1)
                    totalParcelas = 1;

                if (parcelaAtual < 1)
                    parcelaAtual = 1;

                if (parcelaAtual > totalParcelas)
                    parcelaAtual = totalParcelas;

                var quantidadeParcelasParaInserir = totalParcelas - parcelaAtual + 1;
                var valorTotalParaApi = totalParcelas > 1
                    ? valor * quantidadeParcelasParaInserir
                    : valor;

                // ---------------------------------------
                // Ajusta a data da parcela para fatura
                // ---------------------------------------
                DateTime dataFatura = dataCsv;

                while (dataFatura < inicioFatura)
                {
                    dataFatura = dataFatura.AddMonths(1);
                }

                // se passou do fim da fatura, ignora
                if (dataFatura > fimFatura)
                    continue;

                var chavesParcelas = Enumerable
                    .Range(0, quantidadeParcelasParaInserir)
                    .Select(i => BuildCompraKey(PessoaImportacao, dataFatura.AddMonths(i), valor))
                    .ToList();

                if (chavesParcelas.Any(chave => CompraExisteComTolerancia(comprasExistentes, chave, 0.01m)))
                {
                    totalIgnoradas++;
                    if (totalParcelas > 1)
                        totalDuplicidadeParcelada++;
                    continue;
                }

                var compra = new CompraModel
                {
                    Pessoa = PessoaImportacao,
                    Descricao = descricao,
                    ValorTotal = valorTotalParaApi,
                    Data = dataFatura,
                    FormaPgto = "C",
                    TotalParcelas = totalParcelas,
                    ParcelaInicial = parcelaAtual,
                    Fonte = Input.Fonte,
                    Cartao = CartaoImportacao,
                    MesAno = MesFatura
                };

                var json = JsonSerializer.Serialize(compra);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await httpClient.PostAsync(urlPost, content);

                if (response.IsSuccessStatusCode)
                {
                    totalImportadas++;
                    foreach (var chaveParcela in chavesParcelas)
                    {
                        comprasExistentes.Add(chaveParcela);
                    }
                }
                else
                {
                    var msg = await response.Content.ReadAsStringAsync();
                    erros.AppendLine($"Erro ao importar '{descricao}': {msg}");
                }
            }


            Sucesso = totalImportadas > 0;

            Mensagem =
                $"Importação finalizada.\n" +
                $"Importadas: {totalImportadas}\n" +
                $"Ignoradas (já existentes): {totalIgnoradas}";

            if (totalDuplicidadeParcelada > 0)
                Mensagem += $"\nParceladas protegidas contra duplicidade: {totalDuplicidadeParcelada}";

            if (erros.Length > 0)
                Mensagem += "\n\nErros:\n" + erros.ToString();

            return Page();
        }

        private static string BuildCompraKey(string pessoa, DateTime data, decimal valor)
        {
            return $"{pessoa.Trim().ToUpperInvariant()}|" +
                   $"{data:yyyy-MM-dd}|" +
                   $"{valor.ToString(CultureInfo.InvariantCulture)}";
        }

        private static bool CompraExisteComTolerancia(
            IEnumerable<string> comprasExistentes,
            string chaveNova,
            decimal tolerancia)
        {
            if (!TryParseCompraKey(chaveNova, out var pessoaNova, out var dataNova, out var valorNovo))
                return false;

            return comprasExistentes.Any(chaveExistente =>
                TryParseCompraKey(chaveExistente, out var pessoaExistente, out var dataExistente, out var valorExistente) &&
                string.Equals(pessoaExistente, pessoaNova, StringComparison.OrdinalIgnoreCase) &&
                dataExistente.Date == dataNova.Date &&
                Math.Abs(valorExistente - valorNovo) <= tolerancia);
        }

        private static bool TryParseCompraKey(
            string chave,
            out string pessoa,
            out DateTime data,
            out decimal valor)
        {
            pessoa = string.Empty;
            data = default;
            valor = default;
            var partes = chave.Split('|');

            if (partes.Length != 3 ||
                !DateTime.TryParseExact(partes[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out data) ||
                !decimal.TryParse(partes[2], NumberStyles.Any, CultureInfo.InvariantCulture, out valor))
            {
                return false;
            }

            pessoa = partes[0];
            return true;
        }

        private static string[] ParseCsvLine(string line)
        {
            var values = new List<string>();
            var current = new StringBuilder();
            var insideQuotes = false;

            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];

                if (c == '"')
                {
                    if (insideQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        insideQuotes = !insideQuotes;
                    }

                    continue;
                }

                if (c == ',' && !insideQuotes)
                {
                    values.Add(current.ToString());
                    current.Clear();
                    continue;
                }

                current.Append(c);
            }

            values.Add(current.ToString());
            return values.ToArray();
        }

        private static int ParseIntColumn(string[] colunas, int index, int fallback)
        {
            if (colunas.Length <= index)
                return fallback;

            return int.TryParse(colunas[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : fallback;
        }

        public class PeriodoFaturaDto
        {
            public DateTime Inicio { get; set; }
            public DateTime Fim { get; set; }

            public Dictionary<string, int> Fechamentos { get; set; }
        }

        public static string RemoverPalavras(string texto)
        {
            if (string.IsNullOrEmpty(texto))
                return texto;

            var palavrasParaRemover = new List<string> { "Titular", "Adicional" };

            foreach (var palavra in palavrasParaRemover)
            {
                texto = System.Text.RegularExpressions.Regex.Replace(
                    texto,
                    System.Text.RegularExpressions.Regex.Escape(palavra),
                    "",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }

            return texto.Trim();
        }

       
    }
}
