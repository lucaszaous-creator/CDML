using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Recursos;
using CDML.Dominio.Acesso;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recursos;
using CDML.Testes.Financeiro.Apoio;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace CDML.Testes.Recursos;

/// <summary>
/// v98 (plano aprovado pelo dono em 30/11/2026, item 4: "liberar aos poucos"). Função nova nasce em teste; o Master libera só
/// para ele, depois para um perfil, depois para todos, e recolhe quando algo dá errado. Cada passo vale na hora, inteiro, com
/// trilha e auditoria. Sem banco: a regra do catálogo.
/// </summary>
public class CatalogoDaLiberacaoTests
{
    /// <summary>Os recursos que existiam antes da v98: seguem ligados por padrão (o dia de quem já usava não muda).</summary>
    private static readonly string[] AntesDaV98 =
    [
        "portal-do-paciente", "marcar-pelo-portal", "copiar-ultima-evolucao", "modelos-do-medico", "kits-por-diagnostico", "pedido-pelo-portal",
        "pix-no-portal", "recados-internos", "chat-da-equipe", "documento-sem-atendimento", "busca-de-pacientes-no-comando", "leitura-do-boleto",
        "mapa-do-corpo", "ditado-por-voz", "calculadoras-clinicas", "o-que-mudou", "linha-do-tempo", "crm", "crm-whatsapp", "treinamento",
        "recepcao-do-dia", "agenda", "orcamentos", "recados-e-pendencias", "retencao", "pacientes", "caixa-do-balcao", "salas-e-painel", "meu-dia",
        "minha-agenda", "procedimentos", "documentos", "conferir-documento", "exames-de-imagem", "caixa-do-dia", "pacotes", "regua-de-cobranca",
        "contas-a-receber", "contas-a-pagar", "contas-recorrentes", "conciliacao", "previsao-de-caixa", "fluxo-e-resultado", "repasses", "estoque",
        "notas-fiscais", "fechamento-do-mes", "dmed", "painel-do-faturamento", "guias", "autorizacoes", "auditoria-e-lotes", "glosas-e-recursos",
        "quem-leu-o-prontuario", "auditoria", "indicadores", "relatorios", "primeira-configuracao", "convenios-e-precos", "tabela-do-particular",
        "profissionais-da-clinica", "especialidades-e-exames", "cadastros", "integracoes", "importar-planilhas", "exportar-os-dados",
    ];

    [Fact]
    public void Funcao_nova_nasce_em_teste_com_a_rodada_e_as_de_antes_seguem_como_estavam()
    {
        var novos = CatalogoDeRecursos.Todos.Where(r => !AntesDaV98.Contains(r.Chave)).ToList();
        novos.Where(r => r.NovoDesde == null || r.LigadoPorPadrao).Select(r => r.Chave).Should().BeEmpty(
            "função nova entra no catálogo com NovoDesde (a rodada) e desligada: o Master libera aos poucos em Configuração › Recursos");
        CatalogoDeRecursos.Todos.Where(r => AntesDaV98.Contains(r.Chave)).Should().OnlyContain(r => r.NovoDesde == null);
        CatalogoDeRecursos.Todos.Select(r => r.Chave).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void O_alcance_conta_pela_mesma_decisao_usuario_perfil_ambiente()
    {
        var autor = new Autor(Guid.NewGuid(), "Dona Exemplo");
        var agora = new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.FromHours(-3));
        const string chave = CatalogoDeRecursos.LeituraDoBoleto;
        var recepcao = Guid.NewGuid();
        var gerencia = Guid.NewGuid();
        var eu = Guid.NewGuid();
        var pessoas = new List<(Guid, Guid)> { (eu, gerencia), (Guid.NewGuid(), recepcao), (Guid.NewGuid(), recepcao) };
        var regras = new List<RegraDeRecurso> { RegraDeRecurso.Criar(chave, EscopoDoRecurso.Ambiente, "Production", false, autor, agora) };
        AlcanceDoRecurso.Contar(chave, regras, "Production", pessoas).Should().Be((0, 3));
        regras.Add(RegraDeRecurso.Criar(chave, EscopoDoRecurso.Usuario, eu.ToString(), true, autor, agora));
        AlcanceDoRecurso.Contar(chave, regras, "Production", pessoas).Should().Be((1, 3));
        regras.Add(RegraDeRecurso.Criar(chave, EscopoDoRecurso.Perfil, recepcao.ToString(), true, autor, agora));
        AlcanceDoRecurso.Contar(chave, regras, "Production", pessoas).Should().Be((3, 3));
        AlcanceDoRecurso.Contar(chave, regras, "Staging", pessoas).Should().Be((3, 3), "em Homologação vale o padrão (ligado)");
    }
}

/// <summary>Liberar aos poucos num PostgreSQL de verdade, com dados fictícios.</summary>
public class LiberarAosPoucosNoBancoTests
{
    [FatoComBanco]
    public async Task So_para_mim_depois_o_perfil_depois_todos_e_recolher_volta_a_ninguem_com_trilha()
    {
        await using var a = await AmbienteComBanco.CriarAsync(new DateOnly(2026, 11, 30));
        var banco = a.Banco();
        var gerencia = new Perfil("Gerência", false, PerfilDePartida.Nenhum, []);
        var recepcao = new Perfil("Recepção", false, PerfilDePartida.Recepcao, []);
        banco.AddRange(gerencia, recepcao);
        var renata = new Usuario("Renata Exemplo", "renata@clinica.exemplo", gerencia.Id, "hash", a.Relogio.Agora, a.Relogio.Agora);
        var joana = new Usuario("Joana Exemplo", "joana@clinica.exemplo", recepcao.Id, "hash", a.Relogio.Agora, a.Relogio.Agora);
        var bia = new Usuario("Bia Exemplo", "bia@clinica.exemplo", recepcao.Id, "hash", a.Relogio.Agora, a.Relogio.Agora);
        banco.AddRange(renata, joana, bia);
        await banco.SaveChangesAsync();
        a.Usuario.Entrar("Renata Exemplo", [.. UsuarioFalso.TodasAsPermissoes, PermissoesDoAcesso.ConfigurarRecursos], renata.Id);
        const string chave = CatalogoDeRecursos.LeituraDoBoleto;
        var recursos = a.Servico<IServicoDeRecursos>();
        var admin = a.Servico<IAdministracaoDeRecursos>();
        async Task<(int, int)> Alcance()
        {
            var r = (await admin.ListarAsync()).Single(x => x.Chave == chave);
            return (r.LigadoPara, r.Pessoas);
        }

        // Recolher: ninguém vê (é o começo de uma função nova, que nasce em teste).
        (await admin.LiberarAsync(chave, PassoDaLiberacao.Recolher, null, null)).Sucesso.Should().BeTrue();
        (await Alcance()).Should().Be((0, 3));

        // 1. Só para mim: a Renata vê, a recepção não.
        (await admin.LiberarAsync(chave, PassoDaLiberacao.SoParaMim, null, "Testar antes")).Sucesso.Should().BeTrue();
        (await recursos.EstaLigadoParaAsync(chave, renata.Id)).Should().BeTrue();
        (await recursos.EstaLigadoParaAsync(chave, joana.Id)).Should().BeFalse();
        (await Alcance()).Should().Be((1, 3));

        // 2. Para a Recepção: Joana e Bia passam a ver, na hora.
        (await admin.LiberarAsync(chave, PassoDaLiberacao.ParaUmPerfil, recepcao.Id, null)).Sucesso.Should().BeTrue();
        (await recursos.EstaLigadoParaAsync(chave, bia.Id)).Should().BeTrue();
        (await Alcance()).Should().Be((3, 3));
        (await admin.ListarAsync()).Single(x => x.Chave == chave).LigadoAqui.Should().BeFalse("o ambiente segue desligado: são exceções");

        // Prova negativa: repetir o mesmo passo não grava nada; perfil vazio é recusado.
        var repetido = await admin.LiberarAsync(chave, PassoDaLiberacao.ParaUmPerfil, recepcao.Id, null);
        (repetido.Sucesso, repetido.Mensagem).Should().Be((false, "Nada mudou: o recurso já estava assim."));
        (await admin.LiberarAsync(chave, PassoDaLiberacao.ParaUmPerfil, null, null)).Mensagem.Should().Be("Escolha o perfil.");

        // 3. Para todos: o ambiente volta ao padrão (ligado) e as exceções saem; sobra nenhuma regra.
        (await admin.LiberarAsync(chave, PassoDaLiberacao.ParaTodos, null, null)).Sucesso.Should().BeTrue();
        (await Alcance()).Should().Be((3, 3));
        (await a.Banco().Set<RegraDeRecurso>().CountAsync(r => r.Chave == chave)).Should().Be(0, "igual ao padrão, ninguém precisa de exceção");
        (await admin.ListarAsync()).Single(x => x.Chave == chave).Excecoes.Should().Be(0);

        // 4. Recolher (algo deu errado): ninguém vê, na hora, mesmo com o cache lido antes.
        (await recursos.DesligadosAsync()).Should().NotContain(chave);
        (await admin.LiberarAsync(chave, PassoDaLiberacao.Recolher, null, "Erro no teste")).Sucesso.Should().BeTrue();
        (await recursos.DesligadosAsync()).Should().Contain(chave);
        (await Alcance()).Should().Be((0, 3));

        // Trilha: cada regra mexida, com o motivo (o padrão quando não se escreveu); a auditoria no mesmo salvamento.
        var trilha = (await admin.DetalheAsync(chave))!.Trilha;
        trilha.Should().Contain(t => t.AlvoNome == "Produção" && t.De == null && t.Para == false && t.Motivo == "Erro no teste");
        trilha.Should().Contain(t => t.AlvoNome == "Renata Exemplo" && t.Para == true && t.Motivo == "Testar antes");
        trilha.Should().Contain(t => t.AlvoNome == "Perfil Recepção" && t.Para == true && t.Motivo == "Liberar aos poucos: para um perfil");
        trilha.Should().Contain(t => t.AlvoNome == "Perfil Recepção" && t.De == true && t.Para == null && t.Motivo == "Liberar aos poucos: para todos");
        (await a.Banco().Set<RegistroDeAuditoria>().CountAsync(r => r.Acao == "recurso.mudou")).Should().Be(trilha.Count);

        // Prova negativa: sem ConfigurarRecursos, nenhum passo grava regra, trilha nem auditoria (SemPermissao).
        var regrasAntes = await a.Banco().Set<RegraDeRecurso>().CountAsync();
        var trilhaAntes = await a.Banco().Set<MudancaDeRecurso>().CountAsync();
        var auditoriaAntes = await a.Banco().Set<RegistroDeAuditoria>().CountAsync();
        a.Usuario.Entrar("Gerente Exemplo", [PermissoesDoFinanceiro.Ver]);
        foreach (var passo in Enum.GetValues<PassoDaLiberacao>())
        {
            var recusa = await admin.LiberarAsync(chave, passo, recepcao.Id, null);
            (recusa.Sucesso, recusa.Mensagem, recusa.Motivo).Should().Be((false, ServicoDeRecursos.FraseSoDoMaster, MotivoDaFalha.SemPermissao), passo.ToString());
        }

        (await a.Banco().Set<RegraDeRecurso>().CountAsync()).Should().Be(regrasAntes);
        (await a.Banco().Set<MudancaDeRecurso>().CountAsync()).Should().Be(trilhaAntes);
        (await a.Banco().Set<RegistroDeAuditoria>().CountAsync()).Should().Be(auditoriaAntes);
        (await recursos.EstaLigadoParaAsync(chave, joana.Id)).Should().BeFalse();

        // Prova negativa: "Só para mim" pede um usuário do cadastro.
        a.Usuario.Entrar("Fora do cadastro", [.. UsuarioFalso.TodasAsPermissoes, PermissoesDoAcesso.ConfigurarRecursos]);
        (await admin.LiberarAsync(chave, PassoDaLiberacao.SoParaMim, null, null)).Mensagem.Should().Contain("libere para um perfil");
    }
}
