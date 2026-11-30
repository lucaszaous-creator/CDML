#!/usr/bin/env python3
"""Quais telas o robô das mudanças passa neste PR (dono, 28/11/2026: "a cada PR ele teste as mudanças, rígido, até 5 minutos").

Uso: python3 tools/rotas-das-mudancas.py <mudou.txt>
Escreve no $GITHUB_OUTPUT (ou na saída, sem ele):
  rotas=<rotas separadas por vírgula, na ordem de prioridade; vazio = nada a testar>
e explica cada rota na saída (aparece no log do job). O robô lê a lista em CDML_ROBOS_ROTAS.

Como acha as telas (contrato em Shared/CDML/guias-v88/ROBO-DAS-MUDANCAS.md):
1. .razor com @page mudado: as rotas dele.
2. Componente mudado (.razor sem @page, ou o .razor.cs dele): as telas que usam a tag, subindo até achar @page (até 3 níveis).
3. Serviço ou contrato mudado (.cs em src/): as interfaces que o arquivo declara ou implementa; as telas que injetam uma delas
   (@inject / [Inject]). Sem tela que injete, sobe um nível pelas ligações (classe do CDML.Web que usa a interface e implementa
   outra) e procura de novo (até 3 níveis).
4. CSS e JS globais, design system (Design/), moldura (Moldura/, Components/): a amostra fixa de 8 telas principais.
Domínio e infraestrutura sozinhos não viram tela (os testes de unidade e os robôs afetados cobrem); testes e docs não contam.
Rota com parâmetro ({id}), impressão, entrada e portal ficam de fora (o robô entra pelo menu da equipe).
"""
import os
import re
import sys
from pathlib import Path

RAIZ = Path(__file__).resolve().parent.parent
SRC = RAIZ / "src"
WEB = SRC / "CDML.Web"

# A amostra fixa quando o que mudou é de todas as telas: o dia da recepção, a agenda, os pacientes, o consultório, o
# financeiro, a equipe, os relatórios e o Início (a moldura inteira aparece em todas).
AMOSTRA = ["/", "/recepcao", "/recepcao/agenda", "/recepcao/pacientes", "/consultorio", "/receber", "/configuracao/equipe", "/relatorios"]

GLOBAL = re.compile(r"^src/CDML\.Web/(wwwroot/(css|js)/|Design/|Moldura/|Components/)")
FORA = re.compile(r"\{|/imprimir$|^/(entrar|portal|Error|acesso-negado|nao-encontrada|sair)(/|$)")
PAGE = re.compile(r'^@page\s+"([^"]+)"', re.M)
DECLARA = re.compile(r"\b(?:class|record|interface|struct)\s+([A-Z]\w*)")
HERANCA = re.compile(r"\b(?:class|record)\s+([A-Z]\w*)[^{;]*?:\s*([^{;]+)")
INTERFACE = re.compile(r"\binterface\s+(I[A-Z]\w*)")
NIVEIS = 3
# Portas de toda a aplicação (relógio, usuário, banco, arquivos) e interfaces do .NET: todo serviço usa; não dizem qual tela mudou.
PORTAS_DO_NET = {"IDisposable", "IAsyncDisposable", "IEquatable", "IComparable", "IEnumerable", "IReadOnlyList", "IReadOnlyCollection",
                 "IReadOnlyDictionary", "IList", "ICollection", "IDictionary", "IServiceProvider", "ILogger", "IComponent", "IHandleEvent",
                 "IHandleAfterRender", "IHostedService", "IDadosDoFinanceiro", "IDados", "IFormatProvider"}


def ler(p: Path) -> str:
    try:
        return p.read_text(encoding="utf-8")
    except (OSError, UnicodeDecodeError):
        return ""


class Indice:
    """Os .razor e .cs do src, lidos uma vez."""

    def __init__(self):
        self.razor = {p: ler(p) for p in WEB.rglob("*.razor") if "/obj/" not in str(p) and "/bin/" not in str(p)}
        self.cs = {p: ler(p) for p in SRC.rglob("*.cs") if "/obj/" not in str(p) and "/bin/" not in str(p)}
        # As interfaces que cada tipo implementa, juntando as partes de classe parcial.
        self.portas = set(PORTAS_DO_NET)
        for p, t in self.cs.items():
            if "/Portas/" in str(p):
                self.portas |= set(INTERFACE.findall(t))
        self.implementa: dict[str, set[str]] = {}
        for texto in self.cs.values():
            for nome, bases in HERANCA.findall(texto):
                self.implementa.setdefault(nome, set()).update(i for i in re.findall(r"\b(I[A-Z]\w*)\b", bases) if i not in self.portas)

    def rotas(self, razor: Path) -> list[str]:
        return PAGE.findall(self.razor.get(razor, ""))

    def que_usam_a_tag(self, componente: str) -> list[Path]:
        tag = re.compile(r"<(?:[\w.]+\.)?" + re.escape(componente) + r"[\s/>]")
        return [p for p, t in self.razor.items() if p.stem != componente and tag.search(t)]

    def que_injetam(self, interfaces: set[str]) -> list[Path]:
        if not interfaces:
            return []
        alt = "|".join(sorted(map(re.escape, interfaces)))
        inj = re.compile(r"@inject\s+(?:[\w.]+\.)?(?:" + alt + r")\b(?:<[^>]*>)?\s+\w+")
        achadas = [p for p, t in self.razor.items() if inj.search(t)]
        attr = re.compile(r"\[Inject\][^;]*?\b(?:" + alt + r")\b")
        for p, t in self.cs.items():
            if p.name.endswith(".razor.cs") and attr.search(t):
                par = p.with_name(p.name.split(".")[0] + ".razor")
                if par in self.razor:
                    achadas.append(par)
        return achadas

    def ligacoes_que_usam(self, interfaces: set[str]) -> set[str]:
        """Um nível acima: as classes do CDML.Web que usam uma das interfaces e implementam outra (a ligação da tela)."""
        if not interfaces:
            return set()
        uso = re.compile(r"\b(?:" + "|".join(sorted(map(re.escape, interfaces))) + r")\b")
        novas: set[str] = set()
        for p, t in self.cs.items():
            # A prévia implementa tudo sobre dados fictícios: não é a ligação da tela (abriria o sistema inteiro).
            if WEB not in p.parents or "/Previa/" in str(p) or not uso.search(t):
                continue
            for nome in DECLARA.findall(t):
                novas |= self.implementa.get(nome, set())
        return novas - interfaces


def telas_do_componente(ind: Indice, razor: Path, nivel=0, vistos=None) -> list[Path]:
    vistos = vistos if vistos is not None else set()
    if razor in vistos or nivel > NIVEIS:
        return []
    vistos.add(razor)
    if ind.rotas(razor):
        return [razor]
    saida = []
    for pai in ind.que_usam_a_tag(razor.stem):
        saida += telas_do_componente(ind, pai, nivel + 1, vistos)
    return saida


def interfaces_do_arquivo(ind: Indice, texto: str) -> set[str]:
    proprias = set(INTERFACE.findall(texto)) - ind.portas
    for nome in DECLARA.findall(texto):
        proprias |= ind.implementa.get(nome, set())
    return proprias


def escolher(mudou: list[str]) -> tuple[list[str], list[str]]:
    ind = Indice()
    rotas: dict[str, str] = {}   # rota -> por quê (a primeira razão vale: a ordem é a prioridade)
    notas: list[str] = []

    def anotar(rota: str, porque: str):
        if FORA.search(rota):
            return
        rotas.setdefault(rota, porque)

    def das_telas(telas: list[Path], porque: str):
        for t in telas:
            for r in ind.rotas(t):
                anotar(r, porque)

    globais, servicos, componentes = [], [], []
    for arq in mudou:
        if not arq.startswith("src/"):
            continue
        caminho = RAIZ / arq
        if GLOBAL.match(arq):
            globais.append(arq)
            continue
        if arq.endswith(".razor") and arq.startswith("src/CDML.Web/"):
            if caminho.exists() and ind.rotas(caminho):
                das_telas([caminho], f"tela mudada ({arq})")
            elif caminho.exists():
                componentes.append(caminho)
            continue
        if arq.endswith(".razor.cs"):
            par = caminho.with_name(caminho.name.split(".")[0] + ".razor")   # v98: Tela.razor.cs e as partes Tela.Parte.razor.cs
            if par in ind.razor:
                (das_telas([par], f"tela mudada ({arq})") if ind.rotas(par) else componentes.append(par))
            continue
        if arq.endswith(".cs") and caminho.exists() and re.match(r"^src/CDML\.(Web|Aplicacao)/", arq):
            servicos.append(arq)
        elif arq.endswith(".cs"):
            notas.append(f"{arq}: domínio/infraestrutura, sem tela direta (testes de unidade e robôs afetados cobrem)")

    for comp in componentes:
        telas = telas_do_componente(ind, comp)
        das_telas(telas, f"usa o componente {comp.stem}")
        if not telas:
            notas.append(f"{comp.relative_to(RAIZ)}: componente sem tela em até {NIVEIS} níveis")

    for arq in servicos:
        interfaces = interfaces_do_arquivo(ind, ind.cs.get(RAIZ / arq, ""))
        achou = False
        vistas: set[str] = set()
        for _ in range(NIVEIS):
            novas = interfaces - vistas
            if not novas:
                break
            vistas |= novas
            telas = ind.que_injetam(novas)
            if telas:
                for t in telas:
                    for tela in telas_do_componente(ind, t):
                        for r in ind.rotas(tela):
                            anotar(r, f"injeta {', '.join(sorted(novas & set(re.findall(r'I[A-Z]\w*', ind.razor.get(t, '')))) or novas)} ({arq})")
                achou = True
                break
            interfaces = interfaces | ind.ligacoes_que_usam(novas)
        if not achou and arq.startswith("src/CDML.Web/") and "/Previa/" not in arq:
            # Ajudante de tela (classe estática, contrato da tela): as telas que citam o tipo pelo nome.
            nomes = [n for n in DECLARA.findall(ind.cs.get(RAIZ / arq, "")) if len(n) > 6]
            if nomes:
                uso = re.compile(r"\b(?:" + "|".join(map(re.escape, nomes)) + r")\b")
                for t, texto in ind.razor.items():
                    if uso.search(texto):
                        for tela in telas_do_componente(ind, t):
                            for r in ind.rotas(tela):
                                anotar(r, f"usa {Path(arq).stem} ({arq})")
                                achou = True
        if not achou:
            notas.append(f"{arq}: nenhuma tela injeta o que ele declara ou implementa")

    if globais:
        for r in AMOSTRA:
            anotar(r, f"amostra fixa: {', '.join(globais[:3])}{'…' if len(globais) > 3 else ''} é de todas as telas")

    return [f"{r}  ← {p}" for r, p in rotas.items()], notas


def main() -> int:
    if len(sys.argv) < 2:
        print(__doc__)
        return 2
    mudou = [l.strip() for l in Path(sys.argv[1]).read_text(encoding="utf-8").splitlines() if l.strip()]
    linhas, notas = escolher(mudou)
    rotas = [l.split("  ←")[0] for l in linhas]
    print(f"Robô das mudanças: {len(rotas)} tela(s) a passar" + ("" if rotas else " — nada a testar"))
    for l in linhas:
        print("  " + l)
    for n in notas:
        print("  (fora) " + n)
    saida = os.environ.get("GITHUB_OUTPUT")
    texto = f"rotas={','.join(rotas)}\n"
    if saida:
        with open(saida, "a", encoding="utf-8") as f:
            f.write(texto)
    else:
        print(texto, end="")
    return 0


if __name__ == "__main__":
    sys.exit(main())
