using CDML.Dominio.Financeiro;

namespace CDML.Dominio.Recursos;

/// <summary>Onde uma regra de recurso vale. O mais específico vence: usuário, depois perfil, depois ambiente.</summary>
public enum EscopoDoRecurso
{
    Ambiente = 1,
    Perfil = 2,
    Usuario = 3,
}

/// <summary>Um recurso que pode ser ligado ou desligado sem publicar de novo. O catálogo mora no código; o estado, no banco.</summary>
/// <param name="Chave">Identificador estável (minúsculas e hífen). Nunca muda depois de publicado.</param>
/// <param name="Area">A aba da tela Configuração › Recursos.</param>
/// <param name="NovoDesde">
/// v98 (plano aprovado pelo dono, 30/11/2026: "liberar aos poucos"): a rodada em que a função nova entrou. Função nova nasce EM
/// TESTE (desligada para todos) e o Master libera aos poucos: só para ele, para um perfil, para todos. Nulo: recurso de antes da
/// v98, que segue ligado por padrão (o dia de quem já usava não muda).
/// </param>
public sealed record DefinicaoDeRecurso(string Chave, string Nome, string Descricao, string Area, string Onde, bool LigadoPorPadrao = true, string? NovoDesde = null);

/// <summary>
/// Os recursos que a clínica liga e desliga em Configuração › Recursos, todos LIGADOS por padrão (o comportamento de hoje não
/// muda), menos Orçamentos (v89, dono: saiu do menu; nasce desligado e a clínica liga em Recursos). Idempotente: o catálogo é código, não semente; o banco só guarda o que alguém mudou. Recurso que não está aqui
/// (chave desconhecida) vale como ligado: nada some sem querer.
/// </summary>
public static class CatalogoDeRecursos
{
    public const string PortalDoPaciente = "portal-do-paciente";
    public const string MarcarPeloPortal = "marcar-pelo-portal";
    public const string CopiarUltimaEvolucao = "copiar-ultima-evolucao";
    public const string ModelosDoMedico = "modelos-do-medico";
    public const string KitsPorDiagnostico = "kits-por-diagnostico";
    public const string PedidoPeloPortal = "pedido-pelo-portal";
    public const string PixNoPortal = "pix-no-portal";
    public const string RecadosInternos = "recados-internos";
    public const string ChatDaEquipe = "chat-da-equipe";
    public const string DocumentoSemAtendimento = "documento-sem-atendimento";
    public const string BuscaDePacientesNoComando = "busca-de-pacientes-no-comando";
    public const string LeituraDoBoleto = "leitura-do-boleto";
    public const string MapaDoCorpo = "mapa-do-corpo";
    public const string DitadoPorVoz = "ditado-por-voz";
    public const string CalculadorasClinicas = "calculadoras-clinicas";
    public const string OQueMudou = "o-que-mudou";
    public const string LinhaDoTempo = "linha-do-tempo";
    public const string Crm = "crm";
    public const string CrmWhatsApp = "crm-whatsapp";
    public const string Treinamento = "treinamento";

    // Recursos por tela/área (todo o sistema). Todos ligados por padrão: nada muda para quem usa.
    public const string RecepcaoDoDia = "recepcao-do-dia";
    public const string Agenda = "agenda";
    public const string Orcamentos = "orcamentos";
    public const string RecadosEPendencias = "recados-e-pendencias";
    public const string Retencao = "retencao";
    public const string Pacientes = "pacientes";
    public const string CaixaDoBalcao = "caixa-do-balcao";
    public const string SalasEPainel = "salas-e-painel";
    public const string MeuDia = "meu-dia";
    public const string MinhaAgenda = "minha-agenda";
    public const string Procedimentos = "procedimentos";
    public const string Documentos = "documentos";
    public const string ConferirDocumento = "conferir-documento";
    public const string ExamesDeImagem = "exames-de-imagem";
    public const string CaixaDoDia = "caixa-do-dia";
    public const string Pacotes = "pacotes";
    public const string ReguaDeCobranca = "regua-de-cobranca";
    public const string ContasAReceber = "contas-a-receber";
    public const string ContasAPagar = "contas-a-pagar";
    public const string ContasRecorrentes = "contas-recorrentes";
    public const string Conciliacao = "conciliacao";
    public const string PrevisaoDeCaixa = "previsao-de-caixa";
    public const string FluxoEResultado = "fluxo-e-resultado";
    public const string Repasses = "repasses";
    public const string Estoque = "estoque";
    public const string NotasFiscais = "notas-fiscais";
    public const string FechamentoDoMes = "fechamento-do-mes";
    public const string Dmed = "dmed";
    public const string PainelDoFaturamento = "painel-do-faturamento";
    public const string Guias = "guias";
    public const string Autorizacoes = "autorizacoes";
    public const string AuditoriaELotes = "auditoria-e-lotes";
    public const string GlosasERecursos = "glosas-e-recursos";
    public const string QuemLeuOProntuario = "quem-leu-o-prontuario";
    public const string Auditoria = "auditoria";
    public const string Indicadores = "indicadores";
    public const string Relatorios = "relatorios";
    public const string PrimeiraConfiguracao = "primeira-configuracao";
    public const string ConveniosEPrecos = "convenios-e-precos";
    public const string TabelaDoParticular = "tabela-do-particular";
    public const string ProfissionaisDaClinica = "profissionais-da-clinica";
    public const string EspecialidadesEExames = "especialidades-e-exames";
    public const string Cadastros = "cadastros";
    public const string Integracoes = "integracoes";
    public const string ImportarPlanilhas = "importar-planilhas";
    public const string ExportarOsDados = "exportar-os-dados";

    public static readonly IReadOnlyList<DefinicaoDeRecurso> Todos =
    [
        new(PortalDoPaciente, "Portal do paciente", "O paciente entra pelo celular para ver consultas, documentos e pagar.", "Portal", "Portal do paciente, inteiro"),
        new(MarcarPeloPortal, "Marcar pelo portal", "O paciente marca a própria consulta no portal: profissional, dia e horário livre.", "Portal", "Portal › Consultas › Marcar consulta"),
        new(PedidoPeloPortal, "Pedido de agendamento pelo portal",
            "O paciente PEDE o horário no portal e a recepção aceita, recusa ou propõe outro; o horário fica reservado até a resposta. Desligado, o portal marca direto, como antes.",
            "Portal", "Portal › Consultas · Recepção › Pedidos do portal"),
        new(PixNoPortal, "PIX no portal", "O paciente paga as contas em aberto com PIX pelo portal.", "Portal", "Portal › Pagar"),
        new(RecadosInternos, "Recados internos", "Recados da equipe para a equipe, com aviso de quem leu.", "Equipe", "Início › Recados"),
        new(DocumentoSemAtendimento, "Documento sem atendimento", "Emitir receita, atestado ou pedido para um paciente sem abrir um atendimento.", "Consultório", "Consultório › Documentos › Novo documento"),
        new(CopiarUltimaEvolucao, "Copiar a última evolução", "No atendimento, traz o texto e os campos da última evolução finalizada do paciente para editar.",
            "Consultório", "Consultório › Atendimento › Copiar a última evolução"),
        new(ModelosDoMedico, "Modelos da evolução do médico", "O médico cria os próprios modelos de evolução e pode compartilhar com a clínica; no atendimento, \"Usar modelo\" lista os dele, os da clínica e os do catálogo.",
            "Consultório", "Consultório › Meus modelos · Atendimento › Usar modelo"),
        new(KitsPorDiagnostico, "Kits por diagnóstico", "O médico salva kits (evolução, receita, exames, orientações e retorno) e aplica no atendimento como rascunho editável; nada é emitido sozinho.",
            "Consultório", "Consultório › Meus modelos › Kits · Atendimento › Aplicar kit"),
        new(BuscaDePacientesNoComando, "Busca de pacientes no Ctrl K",
            "Ao digitar no Ctrl K, a busca traz pacientes pelo nome, CPF ou telefone, além das telas.", "Equipe", "Ctrl K, em todas as telas"),
        new(LeituraDoBoleto, "Leitura do boleto",
            "Colar a linha digitável ao lançar uma conta a pagar preenche o valor e o vencimento.", "Financeiro", "Financeiro › Contas a pagar › Lançar conta"),
        new(MapaDoCorpo, "Mapa do corpo",
            "No atendimento, o corpo em 3D para avaliar cada região; o exame por região entra na evolução e na folha A4.", "Consultório", "Consultório › Atendimento › Mapa do corpo"),
        new(DitadoPorVoz, "Ditado por voz",
            "No atendimento, o microfone ao lado da evolução e do adendo escreve o que o profissional fala. O reconhecimento é do navegador (no Chrome, o Google processa o áudio); o sistema não grava nem envia áudio. Sem suporte no navegador, o botão não aparece.",
            "Consultório", "Consultório › Atendimento › Evolução"),
        new(CalculadorasClinicas, "Calculadoras clínicas",
            "No atendimento, IMC, dose por peso, clearance de creatinina, idade gestacional e superfície corporal, com o resultado inserido na evolução. Apoio ao cálculo: o profissional confere.",
            "Consultório", "Consultório › Atendimento › Calculadoras"),
        new(OQueMudou, "O que mudou desde a última consulta",
            "No topo do atendimento, o que aconteceu desde a última consulta: exames, documentos, remédios, alergias, medidas, retornos e faltas.",
            "Consultório", "Consultório › Atendimento, no topo"),
        new(LinhaDoTempo, "Linha do tempo do paciente",
            "Um fio só com consultas, evoluções, documentos, arquivos, procedimentos, mapa do corpo e faltas, com filtros.",
            "Consultório", "Consultório › Atendimento › Ver tudo e ficha do paciente › Linha do tempo"),
        new(RecepcaoDoDia, "Recepção do dia", "A fila e os atendimentos do dia na recepção.", "Recepção", "Recepção › Recepção do dia"),
        new(Agenda, "Agenda", "A agenda de marcação de consultas.", "Recepção", "Recepção › Agenda"),
        new(Orcamentos, "Orçamentos", "Orçamentos de particular para o paciente. Sem item no menu: abre pelo endereço recepcao/orcamentos.", "Recepção", "recepcao/orcamentos (sem item no menu)",
            LigadoPorPadrao: false),
        new(RecadosEPendencias, "Recados e pendências", "Os recados e pendências da recepção.", "Recepção", "Recepção › Recados e pendências"),
        new(Retencao, "Pacientes para voltar", "Quem está há X dias sem voltar (regra da clínica, padrão 90 dias), para convidar, ligar ou marcar. Junta a antiga Retenção e a lista do CRM.", "Recepção", "Recepção › Pacientes para voltar"),
        new(Pacientes, "Pacientes", "O cadastro e a ficha dos pacientes.", "Recepção", "Recepção › Pacientes"),
        new(CaixaDoBalcao, "Caixa do balcão", "Receber, sangria e fechar o caixa do balcão.", "Recepção", "Recepção › Caixa"),
        new(SalasEPainel, "Salas e painel de chamada", "As salas e o painel de chamada na TV.", "Recepção", "Recepção › Salas e painel"),
        new(MeuDia, "Meu dia (consultório)", "A fila de hoje do profissional: chamar e atender.", "Consultório", "Consultório › Meu dia"),
        new(MinhaAgenda, "Minha agenda", "A agenda da semana do profissional.", "Consultório", "Consultório › Minha agenda"),
        new(Procedimentos, "Procedimentos", "Os procedimentos feitos na sala.", "Consultório", "Consultório › Procedimentos"),
        new(Documentos, "Documentos do consultório", "Emitir e reimprimir receita, atestado, pedido e laudo.", "Consultório", "Consultório › Documentos"),
        new(ConferirDocumento, "Conferir documento", "Conferir a validade de um documento pelo código.", "Consultório", "Consultório › Conferir documento"),
        new(ExamesDeImagem, "Exames de imagem", "Importar o zip DICOM do exame e imprimir as imagens em folhas A4 (PDF na ficha e no portal).", "Consultório", "Consultório › Exames de imagem"),
        new(CaixaDoDia, "Caixa do dia (particular)", "O caixa do dia do particular, por forma.", "Recepção", "Recepção › Caixa (caixa do dia)"),
        new(Pacotes, "Pacotes", "Venda e uso de pacotes do particular.", "Recepção", "Recepção › Pacotes"),
        new(ReguaDeCobranca, "Régua de cobrança", "A régua de cobrança do particular em atraso.", "Recepção", "Recepção › Régua de cobrança"),
        new(ContasAReceber, "Contas a receber", "As contas a receber e os recebimentos.", "Financeiro", "Financeiro › Contas a receber"),
        new(ContasAPagar, "Contas a pagar", "As contas a pagar e os pagamentos.", "Financeiro", "Financeiro › Contas a pagar"),
        new(ContasRecorrentes, "Contas recorrentes", "As contas que se repetem todo mês.", "Financeiro", "Financeiro › Contas recorrentes"),
        new(Conciliacao, "Conciliação", "A conciliação do extrato com os lançamentos.", "Financeiro", "Financeiro › Conciliação"),
        new(PrevisaoDeCaixa, "Previsão de caixa", "A previsão de caixa dos próximos dias.", "Financeiro", "Financeiro › Previsão de caixa"),
        new(FluxoEResultado, "Fluxo e resultado", "O fluxo de caixa e o resultado do mês.", "Financeiro", "Financeiro › Fluxo e resultado"),
        new(Repasses, "Repasses", "Os repasses aos profissionais.", "Financeiro", "Financeiro › Repasses"),
        new(Estoque, "Estoque", "O estoque de materiais e medicamentos.", "Financeiro", "Financeiro › Estoque"),
        new(NotasFiscais, "Notas fiscais (NFS-e)", "A emissão de NFS-e.", "Financeiro", "Financeiro › Notas fiscais"),
        new(FechamentoDoMes, "Fechamento do mês", "Fechar o mês e o pacote do contador.", "Financeiro", "Financeiro › Fechamento do mês"),
        new(Dmed, "DMED", "A geração da DMED anual.", "Financeiro", "Financeiro › DMED"),
        new(PainelDoFaturamento, "Painel do faturamento", "O painel de faturamento dos convênios.", "Faturamento", "Faturamento › Painel"),
        new(Guias, "Guias", "As guias dos convênios.", "Faturamento", "Faturamento › Guias"),
        new(Autorizacoes, "Autorizações", "As autorizações dos convênios.", "Faturamento", "Faturamento › Autorizações"),
        new(AuditoriaELotes, "Auditoria e lotes", "A auditoria e os lotes TISS.", "Faturamento", "Faturamento › Auditoria e lotes"),
        new(GlosasERecursos, "Glosas e recursos", "As glosas e os recursos de glosa.", "Faturamento", "Faturamento › Glosas e recursos"),
        new(QuemLeuOProntuario, "Quem leu o prontuário", "A trilha de quem leu o prontuário (LGPD).", "Gestão", "Gestão › Quem leu o prontuário"),
        new(Auditoria, "Auditoria", "A linha do tempo de todas as ações, leituras do prontuário e acessos.", "Gestão", "Gestão › Auditoria"),
        new(Indicadores, "Indicadores", "Os indicadores do particular, convênios e metas.", "Análise", "Análise › Indicadores"),
        new(Relatorios, "Relatórios", "Os relatórios de atendimentos, produção e financeiro.", "Análise", "Análise › Relatórios"),
        new(PrimeiraConfiguracao, "Primeira configuração", "O roteiro da primeira configuração da clínica.", "Configuração", "Configuração › Primeira configuração"),
        new(ConveniosEPrecos, "Convênios e preços", "Os convênios e os preços.", "Configuração", "Configuração › Convênios e preços"),
        new(TabelaDoParticular, "Tabela do particular", "A tabela de preços do particular.", "Configuração", "Configuração › Tabela do particular"),
        new(ProfissionaisDaClinica, "Profissionais da clínica", "O cadastro dos profissionais.", "Configuração", "Configuração › Profissionais da clínica"),
        new(EspecialidadesEExames, "Tipos de atendimento e exames", "Os tipos de atendimento e os exames, com os preços.", "Configuração", "Configuração › Serviços e preços"),
        new(Cadastros, "Cadastros gerais", "Contrapartes, contas, centros de custo e feriados.", "Configuração", "Configuração › Cadastros"),
        new(Integracoes, "Integrações", "PIX, WhatsApp, e-mail e dados da clínica.", "Configuração", "Configuração › Integrações"),
        new(ImportarPlanilhas, "Importar planilhas", "Importar pacientes e preços por planilha.", "Configuração", "Configuração › Importar planilhas"),
        new(ExportarOsDados, "Exportar os dados", "A exportação completa dos dados da clínica.", "Configuração", "Configuração › Exportar os dados"),
        new(ChatDaEquipe, "Chat da equipe", "Conversa privada e em grupo entre a equipe, em tempo real, no ícone do alto. Os recados internos antigos ficam no chat, só para ler.", "Equipe", "Ícone do chat, ao lado do sino"),
        new(Crm, "CRM", "Relacionamento com o paciente: a confirmação na Rodada do dia, a caixa de Conversas e a linha do tempo na ficha. A lista de quem está sem voltar é Pacientes para voltar.",
            "Recepção", "Recepção › Rodada do dia, Conversas e ficha do paciente › CRM"),
        new(CrmWhatsApp, "WhatsApp do CRM",
            "O CRM manda os modelos aprovados (confirmação e lembrete de consulta) pela API oficial do WhatsApp. Enquanto a chave da API não estiver configurada no servidor, nada sai: os envios ficam simulados.",
            "Recepção", "Configuração › Integrações › Modelos do WhatsApp"),
        new(Treinamento, "Treinamento",
            "Os vídeos que ensinam a usar o sistema, passo a passo e com legendas; cada perfil vê os seus.", "Equipe", "Treinamento, no fim do menu"),
    ];

    public static IReadOnlyList<string> Areas => Todos.Select(r => r.Area).Distinct().ToList();

    public static DefinicaoDeRecurso? Achar(string chave) => Todos.FirstOrDefault(r => r.Chave == chave);
}

/// <summary>
/// A decisão, num lugar só: a regra do usuário vence a do perfil, que vence a do ambiente; sem regra, o padrão do catálogo;
/// recurso desconhecido, ligado.
/// </summary>
public static class DecisaoDoRecurso
{
    public static bool EstaLigado(string chave, IEnumerable<RegraDeRecurso> regras, string ambiente, Guid? perfilId, Guid? usuarioId)
    {
        ArgumentNullException.ThrowIfNull(regras);
        var definicao = CatalogoDeRecursos.Achar(chave);
        if (definicao is null) return true;
        var doRecurso = regras.Where(r => r.Chave == chave).ToList();
        RegraDeRecurso? De(EscopoDoRecurso escopo, string? alvo) =>
            alvo is null ? null : doRecurso.FirstOrDefault(r => r.Escopo == escopo && string.Equals(r.Alvo, alvo, StringComparison.Ordinal));
        var regra = De(EscopoDoRecurso.Usuario, usuarioId?.ToString())
            ?? De(EscopoDoRecurso.Perfil, perfilId?.ToString())
            ?? De(EscopoDoRecurso.Ambiente, ambiente);
        return regra?.Ligado ?? definicao.LigadoPorPadrao;
    }
}

/// <summary>
/// v98: para quantas pessoas ativas o recurso está ligado agora, pela mesma <see cref="DecisaoDoRecurso"/> (uma regra, um lugar).
/// É o que a tela mostra em "Para quem": ninguém, alguns (em teste) ou todos.
/// </summary>
public static class AlcanceDoRecurso
{
    public static (int Ligados, int Pessoas) Contar(string chave, IEnumerable<RegraDeRecurso> regras, string ambiente, IEnumerable<(Guid Usuario, Guid Perfil)> pessoas)
    {
        ArgumentNullException.ThrowIfNull(pessoas);
        var regrasDoRecurso = regras.Where(r => r.Chave == chave).ToList();
        var lista = pessoas.ToList();
        return (lista.Count(p => DecisaoDoRecurso.EstaLigado(chave, regrasDoRecurso, ambiente, p.Perfil, p.Usuario)), lista.Count);
    }
}

/// <summary>O estado de um recurso num escopo (um ambiente, um perfil ou um usuário). Sem linha, o escopo herda do anterior.</summary>
public sealed class RegraDeRecurso
{
    public const int ChaveMaxima = 100;
    public const int AlvoMaximo = 100;

    private RegraDeRecurso()
    {
        Chave = string.Empty;
        Alvo = string.Empty;
        AlteradaPorNome = string.Empty;
    }

    public Guid Id { get; private set; }
    public string Chave { get; private set; }
    public EscopoDoRecurso Escopo { get; private set; }

    /// <summary>O nome do ambiente, ou o Id do perfil ou do usuário, em texto.</summary>
    public string Alvo { get; private set; }

    public bool Ligado { get; private set; }
    public DateTimeOffset AlteradaEm { get; private set; }
    public string AlteradaPorNome { get; private set; }

    public static RegraDeRecurso Criar(string chave, EscopoDoRecurso escopo, string alvo, bool ligado, Autor autor, DateTimeOffset agora)
    {
        ArgumentNullException.ThrowIfNull(autor);
        if (CatalogoDeRecursos.Achar(chave) is null) throw new RegraVioladaException("Este recurso não existe no sistema.", "chave");
        if (!Enum.IsDefined(escopo)) throw new RegraVioladaException("Escolha onde a regra vale: ambiente, perfil ou usuário.", "escopo");
        if (string.IsNullOrWhiteSpace(alvo) || alvo.Length > AlvoMaximo) throw new RegraVioladaException("Escolha o ambiente, o perfil ou o usuário.", "alvo");
        return new RegraDeRecurso { Id = Guid.NewGuid(), Chave = chave, Escopo = escopo, Alvo = alvo.Trim(), Ligado = ligado, AlteradaEm = agora, AlteradaPorNome = autor.Nome };
    }

    public void Mudar(bool ligado, Autor autor, DateTimeOffset agora)
    {
        ArgumentNullException.ThrowIfNull(autor);
        Ligado = ligado;
        AlteradaEm = agora;
        AlteradaPorNome = autor.Nome;
    }
}

/// <summary>A trilha: cada mudança de um recurso, com quem, quando, de que estado para qual e o motivo. Só acrescenta.</summary>
public sealed class MudancaDeRecurso
{
    public const int MotivoMaximo = 300;

    private MudancaDeRecurso()
    {
        Chave = string.Empty;
        Alvo = string.Empty;
        AlvoNome = string.Empty;
        PorNome = string.Empty;
    }

    public Guid Id { get; private set; }
    public string Chave { get; private set; }
    public EscopoDoRecurso Escopo { get; private set; }
    public string Alvo { get; private set; }

    /// <summary>Como a tela mostra o alvo: "Produção", "Perfil Recepção", "Joana Matos".</summary>
    public string AlvoNome { get; private set; }

    /// <summary>Antes: ligado, desligado ou nulo (herdava).</summary>
    public bool? De { get; private set; }

    /// <summary>Depois: ligado, desligado ou nulo (passa a herdar).</summary>
    public bool? Para { get; private set; }

    public string? Motivo { get; private set; }
    public DateTimeOffset Em { get; private set; }
    public Guid? PorId { get; private set; }
    public string PorNome { get; private set; }

    public static MudancaDeRecurso Registrar(string chave, EscopoDoRecurso escopo, string alvo, string alvoNome, bool? de, bool? para, string? motivo, Autor autor, DateTimeOffset agora)
    {
        ArgumentNullException.ThrowIfNull(autor);
        var m = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        if (m is { Length: > MotivoMaximo }) throw new RegraVioladaException($"Escreva o motivo em até {MotivoMaximo} letras.", "motivo");
        return new MudancaDeRecurso
        {
            Id = Guid.NewGuid(), Chave = chave, Escopo = escopo, Alvo = alvo, AlvoNome = alvoNome, De = de, Para = para, Motivo = m,
            Em = agora, PorId = autor.Id, PorNome = autor.Nome,
        };
    }
}
