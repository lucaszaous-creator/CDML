using CDML.Dominio.Financeiro;

namespace CDML.Dominio.Cadastros;

public enum TipoDeContraparte
{
    Paciente = 1,
    Convenio = 2,
    Fornecedor = 3,
    Profissional = 4,
    Outro = 5
}

/// <summary>
/// Por quais canais a pessoa aceitou receber comunicação (lembrete de vencimento, recibo,
/// cobrança). A régua de cobrança só usa canal consentido. Finalidade (LGPD): avisar sobre
/// valores devidos e enviar comprovantes; nada de propaganda.
/// </summary>
public sealed class ConsentimentoDeComunicacao
{
    public bool Email { get; private set; }

    public bool WhatsApp { get; private set; }

    public bool Sms { get; private set; }

    public DateTimeOffset? RegistradoEm { get; private set; }

    public string? RegistradoPor { get; private set; }

    /// <summary>Como o consentimento foi dado: "ficha assinada na recepção", "pedido por telefone"…</summary>
    public string? Origem { get; private set; }

    public bool AlgumCanal => Email || WhatsApp || Sms;

    public static ConsentimentoDeComunicacao Nenhum() => new();

    public static ConsentimentoDeComunicacao Registrar(bool email, bool whatsApp, bool sms, string? origem, Autor autor, DateTimeOffset agora)
    {
        ArgumentNullException.ThrowIfNull(autor);
        if ((email || whatsApp || sms) && string.IsNullOrWhiteSpace(origem))
        {
            throw new RegraVioladaException("Diga como o consentimento foi dado (por exemplo, \"ficha assinada na recepção\").", "consentimentoOrigem");
        }

        return new ConsentimentoDeComunicacao
        {
            Email = email,
            WhatsApp = whatsApp,
            Sms = sms,
            Origem = origem?.Trim(),
            RegistradoEm = agora,
            RegistradoPor = autor.Nome,
        };
    }
}

/// <summary>Com quem a clínica tem dinheiro a receber ou a pagar: paciente, convênio, fornecedor, profissional ou outro.</summary>
public sealed class Contraparte
{
    private Contraparte()
    {
        Nome = string.Empty;
        Consentimento = ConsentimentoDeComunicacao.Nenhum();
    }

    public Guid Id { get; private set; }

    public TipoDeContraparte Tipo { get; private set; }

    public string Nome { get; private set; }

    public string? NomeFantasia { get; private set; }

    public TipoDeDocumento? TipoDeDocumento { get; private set; }

    /// <summary>Só os caracteres (sem máscara). Nulo quando não informado (paciente sem CPF, por exemplo).</summary>
    public string? Documento { get; private set; }

    public string? Email { get; private set; }

    public string? Telefone { get; private set; }

    public string? Endereco { get; private set; }

    public string? Observacao { get; private set; }

    /// <summary>Convênio: dias da entrega até o crédito. Padrão de 30, editável pelo gestor.</summary>
    public int? PrazoDeRecebimentoEmDias { get; private set; }

    public ConsentimentoDeComunicacao Consentimento { get; private set; }

    public bool Ativa { get; private set; }

    public DateTimeOffset CriadaEm { get; private set; }

    public string? DocumentoFormatado => Documento is null ? null : DocumentoFiscal.Ler(Documento).Formatado;

    public static Contraparte Criar(TipoDeContraparte tipo, string nome, string? documento, DateTimeOffset agora)
    {
        var c = new Contraparte { Id = Guid.NewGuid(), Tipo = tipo, Ativa = true, CriadaEm = agora };
        c.DefinirIdentificacao(nome, null, documento);
        if (tipo == TipoDeContraparte.Convenio)
        {
            c.PrazoDeRecebimentoEmDias = 30;
        }

        return c;
    }

    public void DefinirIdentificacao(string nome, string? nomeFantasia, string? documento)
    {
        if (string.IsNullOrWhiteSpace(nome))
        {
            throw new RegraVioladaException("Informe o nome.", "nome");
        }

        if (nome.Trim().Length > 200)
        {
            throw new RegraVioladaException("O nome passa de 200 caracteres: abrevie.", "nome");
        }

        Nome = nome.Trim();
        NomeFantasia = string.IsNullOrWhiteSpace(nomeFantasia) ? null : nomeFantasia.Trim();
        if (string.IsNullOrWhiteSpace(documento))
        {
            Documento = null;
            TipoDeDocumento = null;
            return;
        }

        var lido = DocumentoFiscal.Ler(documento);
        Documento = lido.Numero;
        TipoDeDocumento = lido.Tipo;
    }

    /// <summary>
    /// O formato do e-mail, numa regra só (D036): nome, uma @ e um domínio com ponto ("nome@dominio.com.br"), sem espaço.
    /// "teste@" não passa (virava o usuário do portal). Vale no novo paciente, na ficha, no pré-cadastro e na régua de cobrança.
    /// </summary>
    public static bool EmailValido(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var e = email.Trim();
        var arroba = e.IndexOf('@', StringComparison.Ordinal);
        if (arroba <= 0 || arroba != e.LastIndexOf('@') || e.Any(char.IsWhiteSpace)) return false;
        var dominio = e[(arroba + 1)..];
        var ponto = dominio.LastIndexOf('.');
        return ponto > 0 && dominio.Length - ponto - 1 >= 2 && !dominio.StartsWith('.') && !dominio.Contains("..", StringComparison.Ordinal);
    }

    public void DefinirContato(string? email, string? telefone, string? endereco)
    {
        if (!string.IsNullOrWhiteSpace(email) && !EmailValido(email))
        {
            throw new RegraVioladaException("E-mail inválido: confira o endereço (exemplo: nome@dominio.com.br).", "email");
        }

        if (!string.IsNullOrWhiteSpace(telefone))
        {
            var digitos = new string(telefone.Where(char.IsAsciiDigit).ToArray());
            if (digitos.Length is < 10 or > 13)
            {
                throw new RegraVioladaException("Telefone inválido: informe DDD e número.", "telefone");
            }
        }

        Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
        Telefone = string.IsNullOrWhiteSpace(telefone) ? null : telefone.Trim();
        Endereco = string.IsNullOrWhiteSpace(endereco) ? null : endereco.Trim();
    }

    public void DefinirObservacao(string? observacao) => Observacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim();

    public void DefinirPrazoDeRecebimento(int? dias)
    {
        if (dias is < 0 or > 365)
        {
            throw new RegraVioladaException("O prazo de recebimento fica entre 0 e 365 dias.", "prazoDeRecebimento");
        }

        PrazoDeRecebimentoEmDias = dias;
    }

    public void DefinirConsentimento(ConsentimentoDeComunicacao consentimento)
    {
        ArgumentNullException.ThrowIfNull(consentimento);
        if (consentimento.Email && Email is null)
        {
            throw new RegraVioladaException("Para consentir e-mail, cadastre o e-mail primeiro.", "consentimentoEmail");
        }

        if ((consentimento.WhatsApp || consentimento.Sms) && Telefone is null)
        {
            throw new RegraVioladaException("Para consentir WhatsApp ou SMS, cadastre o telefone primeiro.", "consentimentoTelefone");
        }

        Consentimento = consentimento;
    }

    public void Ativar() => Ativa = true;

    public void Desativar() => Ativa = false;
}
