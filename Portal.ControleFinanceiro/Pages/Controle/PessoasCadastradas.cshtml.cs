using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Portal.ControleFinanceiro.Pages.Controle;

[Authorize]
public sealed class PessoasCadastradasModel : PageModel
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    public PessoasCadastradasModel(IConfiguration configuration, IHttpClientFactory httpClientFactory)
    {
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var apiUrl = _configuration["UrlApi"];
        if (string.IsNullOrWhiteSpace(apiUrl)) return StatusCode(StatusCodes.Status503ServiceUnavailable);

        try
        {
            using var client = _httpClientFactory.CreateClient();
            var salaries = await client.GetFromJsonAsync<List<RegisteredSalary>>(
                $"{apiUrl}Compra/SalariosCadastrados", cancellationToken) ?? new();
            var people = salaries.Select(item => item.Pessoa?.Trim())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var signedIn = User.Identity?.Name?.Trim();
            if (!string.IsNullOrWhiteSpace(signedIn) &&
                !people.Contains(signedIn, StringComparer.OrdinalIgnoreCase))
                people.Add(signedIn);

            return new JsonResult(people.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase));
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    public sealed class RegisteredSalary
    {
        public string? Pessoa { get; set; }
    }
}
