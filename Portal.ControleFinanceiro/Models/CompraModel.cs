namespace Portal.ControleFinanceiro.Models
{
    public class CompraModel
    {
        public int idLan { get; set; }
        public string FormaPgto { get; set; } = string.Empty;
        public int TotalParcelas { get; set; }
        public int ParcelaInicial { get; set; } = 1;
        public string Descricao { get; set; } = string.Empty;
        public decimal ValorTotal { get; set; }
        public string? MesAno { get; set; }
        public bool ImportacaoPluggy { get; set; }
        public bool ExigirDescricaoNaConferencia { get; set; }
        public DateTime? DataCompraOriginal { get; set; }
        public DateTime Data { get; set; }
        public string Pessoa { get; set; } = string.Empty;  // ✅ Novo
        public string Fonte { get; set; } = string.Empty;   // ✅ Novo
        public string Cartao { get; set; } = string.Empty;   // ✅ Novo
        public string Categoria { get; set; } = string.Empty;
    }
}
