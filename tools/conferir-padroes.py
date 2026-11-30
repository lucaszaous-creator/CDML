#!/usr/bin/env python3
"""Lição 40 do CI (docs/qualidade/licoes-do-ci.md): os padrões que já derrubaram o CI, conferidos em segundos, antes do build.

Uso:
  python3 tools/conferir-padroes.py              (roda no job "conferencias" do CI, com os outros tools/conferir-*.py)
  python3 tools/conferir-padroes.py --provar     (prova negativa: cada erro plantado em tools/padroes-provas/ tem de reprovar)
  python3 tools/conferir-padroes.py --raiz DIR   (confere outra árvore com src/; é o que o --provar usa)

O que reprova (cada regra diz a lição de onde veio):
  1. css-chaves    Lição 35. Todo .css com as chaves { } balanceadas, sem contar comentários nem textos entre aspas.
  2. col-folga     Lição 39. <td class="col-folga"> só com <Celula> dentro (o texto corta com reticências) ou sem texto (um
                   <Medidor>); "col-folga--rotulo" pede "quebra" na coluna seguinte. O <th> é o título da coluna e fica de fora.
  3. botao-ocupado Lição 37. Nenhum <button> com disabled= amarrado a "ocupado" ou "gravando" fora do Botao.razor (o botão
                   desligado perde o foco; o Botao usa aria-disabled).
  4. flutuante     Lição 38. O Flutuante devolve o foco no DisposeAsync, e ninguém mais chama cdml.abrirFlutuante ou
                   cdml.devolverFoco nem desenha a própria janela com aria-modal (cópia que não devolve o foco).
  5. chave         Nenhum "{nome}" nem "{{...}}" em texto de tela de .razor (o modelo aparecendo cru, v91).
     palavra       Nenhuma palavra difícil em texto de tela de .razor (adendo D da v93, palavras-simples.md do Design):
                   contraparte, competência, vigência/vigente, conciliação/conciliar, estorno/estornar, guia baixada/baixar a
                   guia, inadimplência, TUSS (fora de "código TUSS"), CBO (fora de "(CBO)"), natureza, especialidade e "retorno grátis" (v95).
  6. ficticio      Nenhum "(exemplo)", "(fictício)" ou "(fictícia)" num texto da prévia (src/**/Previa/): o dado fictício
                   tem cara de dado de verdade.
  7. atributo-solto Lição 42. Atributo (data-…, aria-…, id, class, @onclick, Nome errado…) passado a um componente nosso que
                   não tem parâmetro com esse nome (sem diferença de maiúscula) nem [Parameter(CaptureUnmatchedValues = true)].
                   Compila e derruba a tela ao desenhar (v95.2, EstadoVazio com data-sem-regras). Lê os parâmetros do .razor,
                   da classe parcial em .cs e da base (@inherits); componente que captura, ou de base que o script não lê, fica de fora.

A exceção é escrita, com motivo, na mesma linha ou na de cima:
  - "palavra-tecnica-justificada: <por quê>" (em comentário // ou @* *@) para a regra palavra;
  - "padrao-justificado: <por quê>" para as outras.
O que já existia quando a regra nasceu e tem dono para trocar está em tools/padroes-conhecidos.json (regra, arquivo, trecho,
dono, motivo): não reprova, e o que for corrigido avisa para sair da lista. A lista só desce.
Sai com código 1 se achar algo novo. Termina em poucos segundos (só lê arquivos).
"""
from __future__ import annotations

import json
import re
import sys
from dataclasses import dataclass
from pathlib import Path

RAIZ_DO_REPO = Path(__file__).resolve().parent.parent
CONHECIDOS = RAIZ_DO_REPO / "tools" / "padroes-conhecidos.json"
PROVAS = RAIZ_DO_REPO / "tools" / "padroes-provas"
IGNORAR_PASTAS = {"bin", "obj", "node_modules", "lib"}
PALAVRA_JUSTIFICADA = "palavra-tecnica-justificada"
PADRAO_JUSTIFICADO = "padrao-justificado"


@dataclass(frozen=True)
class Achado:
    regra: str
    arquivo: str
    linha: int
    trecho: str
    explicacao: str

    def chave(self) -> tuple[str, str, str]:
        return (self.regra, self.arquivo, self.trecho)


def arquivos(raiz: Path, padrao: str):
    src = raiz / "src"
    if not src.exists():
        return
    for a in sorted(src.rglob(padrao)):
        if any(p in IGNORAR_PASTAS for p in a.relative_to(src).parts):
            continue
        yield a


def rel(raiz: Path, a: Path) -> str:
    return a.relative_to(raiz).as_posix()


def linha_de(texto: str, pos: int) -> int:
    return texto.count("\n", 0, pos) + 1


def justificada(linhas: list[str], n: int, marca: str) -> bool:
    """A marca com motivo ("marca: por quê") na linha n (1…) ou na de cima."""
    for i in (n - 1, n - 2):
        if 0 <= i < len(linhas):
            m = re.search(re.escape(marca) + r"\s*:\s*\S", linhas[i])
            if m:
                return True
    return False


def apagar(texto: str, inicio: int, fim: int) -> str:
    """Troca o trecho por espaços, mantendo as quebras de linha (as posições não mudam)."""
    trecho = texto[inicio:fim]
    return texto[:inicio] + re.sub(r"[^\n]", " ", trecho) + texto[fim:]


# ───────────────────────── 1. CSS: chaves balanceadas (lição 35) ─────────────────────────

def conferir_css(raiz: Path) -> list[Achado]:
    achados = []
    for a in arquivos(raiz, "*.css"):
        t = a.read_text(encoding="utf-8")
        nivel, i, n, aberturas = 0, 0, len(t), []
        while i < n:
            c = t[i]
            if t.startswith("/*", i):
                fim = t.find("*/", i + 2)
                i = n if fim < 0 else fim + 2
                continue
            if c in "\"'":
                j = i + 1
                while j < n and t[j] != c and t[j] != "\n":
                    j += 2 if t[j] == "\\" else 1
                i = j + 1
                continue
            if c == "{":
                nivel += 1
                aberturas.append(i)
            elif c == "}":
                nivel -= 1
                if nivel < 0:
                    achados.append(Achado("css-chaves", rel(raiz, a), linha_de(t, i), "}",
                                          "chave } sem { (sobrou ao tirar um bloco?): o navegador descarta a regra seguinte"))
                    nivel = 0
                else:
                    aberturas.pop()
            i += 1
        if nivel > 0:
            achados.append(Achado("css-chaves", rel(raiz, a), linha_de(t, aberturas[-1]), "{",
                                  f"{nivel} chave(s) {{ sem }}: o resto do arquivo vira parte do bloco"))
    return achados


# ───────────────────────── Leitura do .razor ─────────────────────────

COMENTARIO_RAZOR = re.compile(r"@\*.*?\*@", re.S)
COMENTARIO_HTML = re.compile(r"<!--.*?-->", re.S)


def sem_comentarios(t: str) -> str:
    for rx in (COMENTARIO_RAZOR, COMENTARIO_HTML):
        for m in reversed(list(rx.finditer(t))):
            t = apagar(t, m.start(), m.end())
    return t


def fim_do_texto_csharp(t: str, i: int) -> int:
    """i aponta para o início de um literal C# ("…", $"…", @"…", $@"…", '…'); devolve o índice logo depois dele."""
    j = i
    verbatim = interp = False
    while t[j] in "$@":
        verbatim |= t[j] == "@"
        interp |= t[j] == "$"
        j += 1
    aspas = t[j]
    j += 1
    n = len(t)
    if aspas == "'":
        while j < n and t[j] != "'":
            j += 2 if t[j] == "\\" else 1
        return j + 1
    if t.startswith('""', j - 1) and t.startswith('"""', j - 1):  # raw string literal
        fim = t.find('"""', j + 2)
        return n if fim < 0 else fim + 3
    profundidade = 0
    while j < n:
        c = t[j]
        if interp and c == "{":
            if t.startswith("{{", j) and profundidade == 0:
                j += 2
                continue
            profundidade += 1
        elif interp and c == "}" and profundidade > 0:
            profundidade -= 1
        elif profundidade > 0 and c == '"':
            j = fim_do_texto_csharp(t, j) - 1
        elif profundidade == 0:
            if verbatim and c == '"':
                if t.startswith('""', j):
                    j += 2
                    continue
                return j + 1
            if not verbatim and c == "\\":
                j += 2
                continue
            if not verbatim and c == '"':
                return j + 1
            if not verbatim and c == "\n":
                return j
        j += 1
    return n


def textos_csharp(t: str, inicio: int, fim: int):
    """Os literais de texto dentro de um trecho C#: (posição, conteúdo sem os buracos de interpolação, é_interpolado)."""
    i = inicio
    while i < fim:
        c = t[i]
        if t.startswith("//", i):
            nl = t.find("\n", i)
            i = fim if nl < 0 else nl
            continue
        if t.startswith("/*", i):
            f = t.find("*/", i + 2)
            i = fim if f < 0 else f + 2
            continue
        if c == '"' or (c in "$@" and re.match(r'[$@]{1,2}"', t[i:i + 3])):
            if c == "@" and i > 0 and (t[i - 1].isalnum() or t[i - 1] == "_"):
                i += 1
                continue
            f = fim_do_texto_csharp(t, i)
            bruto = t[i:f]
            interpolado = bruto.lstrip("@").startswith("$")
            corpo = bruto.lstrip("$@")[1:-1] if bruto.endswith('"') else bruto.lstrip("$@")[1:]
            if interpolado:
                corpo = tirar_buracos(corpo)
            yield i, corpo, interpolado
            i = f
            continue
        if c == "'":
            i = fim_do_texto_csharp(t, i)
            continue
        i += 1


def tirar_buracos(corpo: str) -> str:
    """"Olá, {nome}!" interpolado → "Olá, ⟨⟩!" (o buraco é código, não texto de tela)."""
    saida, prof, j = [], 0, 0
    while j < len(corpo):
        c = corpo[j]
        if c == "{" and prof == 0 and corpo.startswith("{{", j):
            saida.append("{")
            j += 2
            continue
        if c == "}" and prof == 0 and corpo.startswith("}}", j):
            saida.append("}")
            j += 2
            continue
        if c == "{":
            if prof == 0:
                saida.append("⟨⟩")
            prof += 1
        elif c == "}" and prof > 0:
            prof -= 1
        elif prof == 0:
            saida.append(c)
        j += 1
    return "".join(saida)


def fecha(t: str, i: int, abre: str, fecha_: str) -> int:
    """i aponta para "abre"; devolve o índice logo depois do "fecha" que casa, pulando literais C#."""
    prof, n = 0, len(t)
    while i < n:
        c = t[i]
        if c == '"' or (c in "$@" and re.match(r'[$@]{1,2}"', t[i:i + 3])):
            i = fim_do_texto_csharp(t, i)
            continue
        if c == "'" and abre != "<":
            i = fim_do_texto_csharp(t, i)
            continue
        if c == abre:
            prof += 1
        elif c == fecha_:
            prof -= 1
            if prof == 0:
                return i + 1
        i += 1
    return n


@dataclass
class Trecho:
    """Um pedaço de texto que pode aparecer na tela, com a posição no arquivo."""
    pos: int
    texto: str
    de_codigo: bool  # literal C# (pode ser chave técnica) ou texto da marcação


ATRIBUTOS_TECNICOS = re.compile(
    r"^(class|id|href|for|name|type|style|role|src|rel|target|autocomplete|inputmode|pattern|tabindex|scope|colspan|rowspan|"
    r"method|action|enctype|accept|lang|dir|width|height|viewbox|fill|stroke|d|xmlns|points|cx|cy|r|x|y|transform|step|min|max|"
    r"value|key|ref|data-[\w-]+|aria-(controls|describedby|labelledby|owns|haspopup|expanded|selected|checked|pressed|hidden|"
    r"current|live|modal|invalid|disabled|activedescendant|multiselectable|busy|atomic|level|sort|valuenow|valuemin|valuemax)|"
    r"@[\w:-]+|Id|Icone|Tipo|Lado|Classe|Chave|Valor|Valores|Href|Alvo|Rota|Area|AcaoId|Formato|Tamanho|Nome|Modo|Variante|"
    r"Coluna|Campo|Ordem|Largura|Altura|Cor|Tom|Escala|Destino|Para|De|Ate|Grupo|Perfil|Permissao|Filtro|Secao|Aba|Abas|"
    r"Estado|Name|Seletor|Unidade|UnidadeNoSingular|TabIndex)$",
    re.I)

PALAVRAS_DE_CODIGO = re.compile(r"^\s*(case\b|var\b|break;|return\b|default:|else\b|try\b|catch\b|finally\b|using\b|await\b|throw\b)")


def trechos_do_razor(t: str) -> list[Trecho]:
    """Separa o texto de tela (nós de texto, atributos visíveis, literais C#) do resto, num .razor já sem comentários."""
    trechos: list[Trecho] = []
    n = len(t)
    blocos_de_codigo = []
    for m in re.finditer(r"@(code|functions)\s*\{", t):
        inicio = m.end() - 1
        blocos_de_codigo.append((m.start(), fecha(t, inicio, "{", "}")))

    def em_bloco(p: int) -> tuple[int, int] | None:
        for a, b in blocos_de_codigo:
            if a <= p < b:
                return a, b
        return None

    def codigo(a: int, b: int) -> None:
        for pos, corpo, _ in textos_csharp(t, a, b):
            trechos.append(Trecho(pos, corpo, True))

    i = 0
    texto_ini = 0
    buf: list[tuple[int, str]] = []

    def soltar_texto() -> None:
        if not buf:
            return
        pos = buf[0][0]
        txt = "".join(s for _, s in buf)
        buf.clear()
        # Linhas de C# soltas no meio da marcação (dentro de @if { … } e @switch): não são texto de tela.
        limpas = []
        for linha in txt.split("\n"):
            s = linha.strip()
            if not s or PALAVRAS_DE_CODIGO.match(s) or s.endswith(";") or "=>" in s or s in "{}":
                limpas.append("")
            else:
                limpas.append(linha)
        txt = "\n".join(limpas)
        if txt.strip():
            trechos.append(Trecho(pos, txt, False))

    while i < n:
        bloco = em_bloco(i)
        if bloco:
            soltar_texto()
            codigo(bloco[0], bloco[1])
            i = bloco[1]
            continue
        c = t[i]
        if c == "@":
            if t.startswith("@@", i):
                buf.append((i, "@"))
                i += 2
                continue
            soltar_texto()
            j = i + 1
            if j < n and t[j] == "(":
                f = fecha(t, j, "(", ")")
                codigo(j, f)
                i = f
                continue
            if j < n and t[j] == "{":
                f = fecha(t, j, "{", "}")
                codigo(j, f)
                i = f
                continue
            m = re.match(r"(if|else\s+if|foreach|for|while|switch|using|lock)\s*\(", t[j:])
            if m:
                p = j + m.end() - 1
                f = fecha(t, p, "(", ")")
                codigo(p, f)
                i = f
                continue
            m = re.match(r"(else|try|catch|finally|do)\b", t[j:])
            if m:
                i = j + m.end()
                continue
            m = re.match(r"(page|layout|inherits|implements|inject|using|attribute|rendermode|typeparam|namespace|preservewhitespace)\b[^\n]*", t[j:])
            if m:
                i = j + m.end()
                continue
            # @identificador.cadeia(args)[i]?.mais — expressão implícita
            m = re.match(r"(await\s+)?[A-Za-z_][\w]*", t[j:])
            if m:
                k = j + m.end()
                while k < n:
                    if t[k] == "(":
                        f = fecha(t, k, "(", ")")
                        codigo(k, f)
                        k = f
                    elif t[k] == "[":
                        k = fecha(t, k, "[", "]")
                    elif t[k] in ".?" and k + 1 < n and (t[k + 1].isalpha() or t[k + 1] == "_" or (t[k] == "?" and t[k + 1] == ".")):
                        k += 1 if t[k] == "." else 2
                        m2 = re.match(r"[A-Za-z_]\w*", t[k:])
                        if not m2:
                            break
                        k += m2.end()
                    elif t[k] == "<" and re.match(r"<[A-Z]\w*>", t[k:]):  # genérico
                        k = t.index(">", k) + 1
                    else:
                        break
                i = k
                continue
            i += 1
            continue
        if c == "<" and re.match(r"</?[A-Za-z]", t[i:i + 2]):
            soltar_texto()
            i = ler_marca(t, i, trechos, codigo)
            continue
        if c in "{}":
            crua = CHAVE_CRUA.match(t, i)
            if crua:  # "{nome}" ou "{{…}}" no meio do texto: é texto de tela, não o bloco de um @if
                buf.append((i, crua.group(0)))
                i = crua.end()
                continue
            soltar_texto()
            i += 1
            continue
        buf.append((i, c))
        i += 1
    soltar_texto()
    return trechos


EXPRESSAO_CSHARP = re.compile(r"^\s*!?[A-Za-z_][\w]*(\.[A-Za-z_]\w*)+\s*$|==|!=|=>|&&|\|\||^\s*_\w+|^\s*(true|false|null)\s*$|^\s*new\b|^\s*\(")


def ler_marca(t: str, i: int, trechos: list[Trecho], codigo) -> int:
    """Lê <Tag atr="…" …> e guarda o valor dos atributos visíveis; devolve o índice depois do >."""
    n = len(t)
    m = re.match(r"</?([A-Za-z][\w.:-]*)", t[i:])
    j = i + m.end()
    while j < n and t[j] != ">":
        if t[j].isspace() or t[j] == "/":
            j += 1
            continue
        a = re.match(r"(@?[\w:.\-]+)", t[j:])
        if not a:
            j += 1
            continue
        nome = a.group(1)
        j += a.end()
        while j < n and t[j] in " \t":
            j += 1
        if j >= n or t[j] != "=":
            continue
        j += 1
        while j < n and t[j] in " \t":
            j += 1
        if j < n and t[j] in "\"'":
            aspas = t[j]
            k = j + 1
            while k < n and t[k] != aspas:
                if t[k] == "@" and k + 1 < n and t[k + 1] == "(":
                    k = fecha(t, k + 1, "(", ")")
                    continue
                k += 1
            valor_ini, valor_fim = j + 1, k
            j = k + 1
        else:
            k = j
            while k < n and not t[k].isspace() and t[k] != ">":
                if t[k] == "(":
                    k = fecha(t, k, "(", ")")
                    continue
                k += 1
            valor_ini, valor_fim = j, k
            j = k
        valor = t[valor_ini:valor_fim]
        tecnico = bool(ATRIBUTOS_TECNICOS.match(nome)) or nome.startswith("@") or nome.startswith("On")
        # Parâmetro de componente (<Maiuscula …>) que não é texto é C# mesmo sem @: "p.Conciliadas", "_filtro == X", "v => …".
        if m.group(1)[:1].isupper() and EXPRESSAO_CSHARP.search(valor):
            if not tecnico:
                codigo(valor_ini, valor_fim)
            continue
        if valor.startswith("@") or (nome.startswith("@") or nome.startswith("On")):
            if not tecnico:
                codigo(valor_ini, valor_fim)
            continue
        if tecnico:
            continue
        # Texto com @expr no meio: o texto é de tela; as expressões, código.
        partes = re.split(r"(@\([^)]*\)|@[A-Za-z_][\w.]*)", valor)
        pos = valor_ini
        for p in partes:
            if p.startswith("@("):
                codigo(pos + 1, pos + len(p))
            elif p and not p.startswith("@"):
                trechos.append(Trecho(pos, p, False))
            pos += len(p)
    return j + 1


# ───────────────────────── 5. Chaves e palavras ─────────────────────────

CHAVE_CRUA = re.compile(r"\{\{[^{}]*\}\}|\{[A-Za-zÀ-ú_][\wÀ-ú]*\}")
SO_IDENTIFICADOR = re.compile(r"^[\w.\-:/#?=&%]*$")
LINHA_DE_LOG = re.compile(r"\bLog\w*\.Log\w*\s*\(|\bLogger\.|\.Log(Error|Warning|Information|Debug|Trace|Critical)\s*\(|\bnameof\s*\(|"
                          r"InvokeVoidAsync|InvokeAsync<|\bNavigateTo\s*\(|Usuario\.Pode\(|\bthrow new\b|Debug\.|Trace\.")

PALAVRAS = [
    (re.compile(r"\bcontrapartes?\b", re.I), "contraparte → cliente ou fornecedor"),
    (re.compile(r"\bcompet[êe]ncias?\b", re.I), "competência → mês"),
    (re.compile(r"\bvig[êe]ncias?\b|\bvigentes?\b", re.I), "vigência/vigente → vale desde/valendo"),
    (re.compile(r"\bconcilia(ção|ções|r|da|das|do|dos)\b", re.I), "conciliação → conferir o extrato"),
    (re.compile(r"\bestorn(o|os|ar|ado|ada|ados|adas|e|a|ou|ará)\b", re.I), "estorno/estornar → devolução/devolver"),
    (re.compile(r"\bguias? baixadas?\b|\bbaixar (a |as )?guias?\b|\bbaixas? d[ae]s? guias?\b|\bbaixar em lote\b", re.I),
     "baixar a guia/guia baixada → registrar a guia/guia registrada"),
    (re.compile(r"\binadimpl[êe]ncias?\b|\binadimplentes?\b", re.I), "inadimplência → em atraso"),
    (re.compile(r"(?<![Cc]ódigo )(?<![Cc]ódigos )(?<!\()\bTUSS\b(?!\))"), "TUSS → código (\"o código TUSS do convênio\")"),
    (re.compile(r"(?<!\()\bCBO\b(?!\))"), "CBO → código da profissão (CBO)"),
    (re.compile(r"\bnaturezas?\b", re.I), "natureza → tipo"),
    # v95 (dono, 29/11): sem especialidade nas telas; só profissional e tipo de atendimento (CONTRATO-v95.md).
    # O "x.Especialidade" de uma expressão é propriedade, não texto: só a palavra solta conta.
    (re.compile(r"(?<![.\w])especialidades?\b", re.I), "especialidade → tipo de atendimento ou profissional"),
    # v95, adendo do dono: o retorno é um tipo de atendimento comum, com o próprio preço (pode ser R$ 0,00); nada de "grátis no prazo".
    (re.compile(r"\bretornos? gr[áa]tis\b|\bgr[áa]tis no prazo\b|\bgr[áa]tis em até\b", re.I),
     "retorno grátis → o retorno é um tipo de atendimento com preço próprio"),
]


def conferir_razor(raiz: Path) -> list[Achado]:
    achados: list[Achado] = []
    for a in arquivos(raiz, "*.razor"):
        original = a.read_text(encoding="utf-8")
        linhas = original.splitlines()
        t = sem_comentarios(original)
        r = rel(raiz, a)
        for tr in trechos_do_razor(t):
            n = linha_de(t, tr.pos)
            texto = tr.texto
            if tr.de_codigo:
                linha_toda = linhas[n - 1] if n - 1 < len(linhas) else ""
                if SO_IDENTIFICADOR.match(texto) or LINHA_DE_LOG.search(linha_toda):
                    continue
            for m in CHAVE_CRUA.finditer(texto):
                if not justificada(linhas, n, PADRAO_JUSTIFICADO):
                    achados.append(Achado("chave", r, n, m.group(0),
                                          "chave de modelo crua no texto de tela: troque pelo valor (interpolação) ou tire"))
            for rx, troca in PALAVRAS:
                for m in rx.finditer(texto):
                    if justificada(linhas, n, PALAVRA_JUSTIFICADA):
                        continue
                    achados.append(Achado("palavra", r, n, contexto(texto, m), f"palavra difícil na tela: {troca}"))
        achados += conferir_col_folga(raiz, a, t, linhas)
        achados += conferir_botao_ocupado(raiz, a, t, linhas)
        achados += conferir_janela_propria(raiz, a, t, linhas)
    return achados


def conferir_partes_de_tela(raiz: Path) -> list[Achado]:
    """v98 (item 10, telas divididas): a parte de uma tela (Tela.Parte.razor.cs) leva o texto de tela junto (avisos, títulos de
    confirmação). Os literais dela passam pelas mesmas regras de texto do .razor (chave crua e palavra difícil)."""
    achados: list[Achado] = []
    for a in arquivos(raiz, "*.razor.cs"):
        t = a.read_text(encoding="utf-8")
        linhas = t.splitlines()
        r = rel(raiz, a)
        for pos, texto, _ in textos_csharp(t, 0, len(t)):
            n = linha_de(t, pos)
            linha_toda = linhas[n - 1] if n - 1 < len(linhas) else ""
            if SO_IDENTIFICADOR.match(texto) or LINHA_DE_LOG.search(linha_toda):
                continue
            for m in CHAVE_CRUA.finditer(texto):
                if not justificada(linhas, n, PADRAO_JUSTIFICADO):
                    achados.append(Achado("chave", r, n, m.group(0),
                                          "chave de modelo crua no texto de tela: troque pelo valor (interpolação) ou tire"))
            for rx, troca in PALAVRAS:
                for m in rx.finditer(texto):
                    if not justificada(linhas, n, PALAVRA_JUSTIFICADA):
                        achados.append(Achado("palavra", r, n, contexto(texto, m), f"palavra difícil na tela: {troca}"))
    return achados


# v95.1 (QA de Serviços e preços): o nome e a descrição de uma permissão aparecem em Acessos › Perfis, mas moram num atributo
# C# ([Permissao("Área", "verbo", Descricao = "...")]), fora do .razor. Aqui só valem as palavras de função que saiu inteira
# (v95: especialidade, retorno grátis); as de linguagem simples ("conciliar", "estornar") seguem só no .razor.
PALAVRAS_QUE_SAIRAM = PALAVRAS[-2:]
ATRIBUTO_DE_PERMISSAO = re.compile(r"\[Permissao\(")


def conferir_permissoes(raiz: Path) -> list[Achado]:
    achados: list[Achado] = []
    for a in arquivos(raiz, "*.cs"):
        t = a.read_text(encoding="utf-8")
        if "[Permissao(" not in t:
            continue
        linhas = t.splitlines()
        for m in ATRIBUTO_DE_PERMISSAO.finditer(t):
            fim = fecha(t, m.end() - 1, "(", ")")
            for pos, corpo, _ in textos_csharp(t, m.end(), fim):
                n = linha_de(t, pos)
                for rx, troca in PALAVRAS_QUE_SAIRAM:
                    for p in rx.finditer(corpo):
                        if not justificada(linhas, n, PALAVRA_JUSTIFICADA):
                            achados.append(Achado("palavra", rel(raiz, a), n, contexto(corpo, p),
                                                  f"palavra de função que saiu, no nome da permissão (Acessos › Perfis): {troca}"))
    return achados


def contexto(texto: str, m: re.Match) -> str:
    ini = max(0, m.start() - 25)
    fim = min(len(texto), m.end() + 25)
    return re.sub(r"\s+", " ", texto[ini:fim]).strip()


# ───────────────────────── 2. col-folga (lição 39) ─────────────────────────

CELULA_ABRE = re.compile(r"<(td|th)\b([^>]*?)>", re.S)
SEM_TEXTO_DENTRO = ("Medidor", "Icone", "Interruptor", "input", "svg")


def tem_texto(conteudo: str) -> bool:
    """A célula mostra texto? Tira o controle de fluxo (@if (…) { … }) e as marcas que não têm texto (o <Medidor> é uma barra)."""
    c = re.sub(r"@(if|else\s+if|foreach|for)\s*\((?:[^()]|\([^()]*\))*\)", " ", conteudo)
    c = re.sub(r"@?else\b", " ", c)
    for nome in SEM_TEXTO_DENTRO:
        c = re.sub(r"<" + nome + r"\b(?:[^<>\"]|\"[^\"]*\")*/?>", " ", c)
    c = re.sub(r"<[^>]*>", " ", c)
    return bool(re.search(r"[^\s{}]", c))


def classes(attrs: str) -> str:
    m = re.search(r'\bclass\s*=\s*"([^"]*)"', attrs)
    return m.group(1) if m else ""


def conferir_col_folga(raiz: Path, a: Path, t: str, linhas: list[str]) -> list[Achado]:
    achados = []
    celulas = list(CELULA_ABRE.finditer(t))
    for idx, m in enumerate(celulas):
        tag, attrs = m.group(1), m.group(2)
        cls = classes(attrs)
        if not re.search(r"(^|\s|\))col-folga(\s|$|\")", cls + " ") and "col-folga " not in cls + " ":
            continue
        n = linha_de(t, m.start())
        if justificada(linhas, n, PADRAO_JUSTIFICADO):
            continue
        rotulo = "col-folga--rotulo" in cls
        if rotulo and tag == "td":
            # A próxima célula da mesma linha tem de quebrar o texto.
            fim_linha = t.find("</tr>", m.end())
            prox = celulas[idx + 1] if idx + 1 < len(celulas) else None
            if prox is None or (fim_linha >= 0 and prox.start() > fim_linha):
                continue
            if "quebra" not in classes(prox.group(2)):
                achados.append(Achado("col-folga", rel(raiz, a), linha_de(t, prox.start()), f"<{prox.group(1)}{prox.group(2)}>"[:90],
                                      "a coluna depois de col-folga--rotulo precisa de \"quebra quebra--livre\" (senão alarga a tabela no tablet)"))
            continue
        if tag == "th":
            continue
        fim = t.find("</td>", m.end())
        conteudo = t[m.end():fim if fim >= 0 else len(t)]
        if "<Celula" in conteudo or re.search(r'class="[^"]*\bcelula\b', conteudo) or not tem_texto(conteudo):
            continue
        achados.append(Achado("col-folga", rel(raiz, a), n, re.sub(r"\s+", " ", f"<td{attrs}>{conteudo}")[:90],
                              "col-folga corta com reticências só dentro de <Celula>; sem ela o texto passa por cima da coluna ao lado. "
                              "Rótulo curto: col-folga col-folga--rotulo"))
    return achados


# ───────────────────────── 3. Botão ocupado (lição 37) ─────────────────────────

BOTAO = re.compile(r"<button\b[^>]*>", re.S)
# (?<![-\w]): "aria-disabled" é o jeito certo (lição 37) e não pode casar como "disabled".
DESLIGADO_OCUPADO = re.compile(r"(?<![-\w])disabled\s*=\s*\"[^\"]*(ocupad|gravand|salvand|enviand|processand|busy)[^\"]*\"", re.I)


def conferir_botao_ocupado(raiz: Path, a: Path, t: str, linhas: list[str]) -> list[Achado]:
    if a.name == "Botao.razor":
        return []
    achados = []
    for m in BOTAO.finditer(t):
        d = DESLIGADO_OCUPADO.search(m.group(0))
        if not d:
            continue
        n = linha_de(t, m.start() + d.start())
        if justificada(linhas, n, PADRAO_JUSTIFICADO):
            continue
        achados.append(Achado("botao-ocupado", rel(raiz, a), n, d.group(0),
                              "botão ocupado com disabled perde o foco: use <Botao Ocupado=…> (aria-disabled) ou aria-disabled"))
    return achados


# ───────────────────────── 4. Pop-out que devolve o foco (lição 38) ─────────────────────────

JANELA_PROPRIA = re.compile(r"aria-modal\s*=\s*\"true\"")


def conferir_janela_propria(raiz: Path, a: Path, t: str, linhas: list[str]) -> list[Achado]:
    if a.name == "Flutuante.razor":
        return []
    achados = []
    for m in JANELA_PROPRIA.finditer(t):
        n = linha_de(t, m.start())
        if justificada(linhas, n, PADRAO_JUSTIFICADO):
            continue
        achados.append(Achado("flutuante", rel(raiz, a), n, m.group(0),
                              "janela própria (aria-modal) fora do Flutuante: use <Flutuante>, que prende o Tab e devolve o foco"))
    for m in re.finditer(r"cdml\.(abrirFlutuante|devolverFoco)", t):
        n = linha_de(t, m.start())
        if justificada(linhas, n, PADRAO_JUSTIFICADO):
            continue
        achados.append(Achado("flutuante", rel(raiz, a), n, m.group(0),
                              "só o Flutuante abre a janela e devolve o foco: use <Flutuante> no lugar da cópia"))
    return achados


def conferir_flutuante(raiz: Path) -> list[Achado]:
    achados = []
    f = next((a for a in arquivos(raiz, "Flutuante.razor")), None)
    if f is None:
        return achados
    t = sem_comentarios(f.read_text(encoding="utf-8"))
    dispose = re.search(r"DisposeAsync\s*\(\s*\)\s*\{(?P<corpo>[\s\S]*?)\n    \}", t)
    if "IAsyncDisposable" not in t or not dispose or "cdml.devolverFoco" not in dispose.group("corpo"):
        achados.append(Achado("flutuante", rel(raiz, f), 1, "DisposeAsync",
                              "o Flutuante tem de devolver o foco no DisposeAsync (pop-out tirado com @if, lição 38)"))
    for a in arquivos(raiz, "*.cs"):
        texto = a.read_text(encoding="utf-8")
        for m in re.finditer(r"cdml\.(abrirFlutuante|devolverFoco)", texto):
            achados.append(Achado("flutuante", rel(raiz, a), linha_de(texto, m.start()), m.group(0),
                                  "só o Flutuante abre a janela e devolve o foco: use <Flutuante> no lugar da cópia"))
    return achados


# ───────────────────────── 6. Dado fictício com cara de verdade ─────────────────────────

MARCA_FICTICIA = re.compile(r"\((exemplo|fict[íi]cio|fict[íi]cia)\)", re.I)


def conferir_previa(raiz: Path) -> list[Achado]:
    achados = []
    for a in arquivos(raiz, "*.cs"):
        if "Previa" not in a.relative_to(raiz).parts and "Previa" not in a.stem:
            continue
        t = a.read_text(encoding="utf-8")
        linhas = t.splitlines()
        for pos, corpo, _ in textos_csharp(t, 0, len(t)):
            for m in MARCA_FICTICIA.finditer(corpo):
                n = linha_de(t, pos)
                if justificada(linhas, n, PADRAO_JUSTIFICADO):
                    continue
                achados.append(Achado("ficticio", rel(raiz, a), n, contexto(corpo, m),
                                      "o dado da prévia é fictício pelo nome (Fictícia/Fictício, @exemplo.invalid), sem a marca entre parênteses"))
    return achados


# ───────────────────────── 7. Atributo solto num componente nosso (lição 42) ─────────────────────────
# O Blazor só aceita no componente o que é [Parameter] (o nome, sem diferença de maiúscula) ou, se houver, o que cai no
# [Parameter(CaptureUnmatchedValues = true)]. Qualquer outro atributo (data-…, aria-…, id, class, @onclick…) compila e
# derruba a tela inteira na hora de desenhar: "X does not have a property matching the name 'data-y'" (v95.2, EstadoVazio).

PARAMETRO = re.compile(r"\[\s*Parameter\b(?P<args>[^\]]*)\](?:\s*\[[^\]]*\])*\s*(?:(?:public|protected|internal|private|virtual|override|new|required)\s+)*"
                       r"[\w<>\[\]?,.\s()]+?\b(?P<nome>\w+)\s*(?:\{|=>)", re.S)
CAPTURA = re.compile(r"CaptureUnmatchedValues\s*=\s*true")
HERDA_RAZOR = re.compile(r"^@inherits\s+([\w.]+)", re.M)
TIPO_GENERICO = re.compile(r"^@typeparam\s+(\w+)", re.M)
CLASSE_CS = re.compile(r"\bclass\s+(?P<nome>\w+)\s*(?:<[^>{]*>)?\s*(?::\s*(?P<base>[\w.]+))?")
# Bases do framework: o que elas aceitam por atributo (None = captura tudo).
BASES_DO_FRAMEWORK: dict[str, set[str] | None] = {
    "ComponentBase": set(), "LayoutComponentBase": {"body"}, "OwningComponentBase": set(),
    "InputBase": None, "InputText": None, "InputNumber": None, "InputDate": None, "InputSelect": None,
    "InputCheckbox": None, "InputTextArea": None, "InputFile": None,
}
# Diretivas do Razor que não viram atributo do componente.
DIRETIVAS = {"@ref", "@key", "@rendermode", "@formname", "@typeparam", "context"}


@dataclass
class Componente:
    parametros: set[str]
    captura: bool
    base: str | None
    genericos: set[str]


def _parametros(texto: str) -> tuple[set[str], bool]:
    nomes = {m.group("nome").lower() for m in PARAMETRO.finditer(texto)}
    return nomes, bool(CAPTURA.search(texto))


def indice_de_componentes(raiz: Path) -> dict[str, Componente]:
    """Cada componente do projeto (o .razor, a classe parcial em .cs e o componente só em .cs), pelo nome curto."""
    comps: dict[str, Componente] = {}

    def juntar(nome: str, params: set[str], captura: bool, base: str | None, genericos: set[str]):
        c = comps.setdefault(nome, Componente(set(), False, None, set()))
        c.parametros |= params
        c.captura = c.captura or captura
        c.base = c.base or base
        c.genericos |= genericos

    for a in arquivos(raiz, "*.razor"):
        t = sem_comentarios(a.read_text(encoding="utf-8"))
        params, captura = _parametros(t)
        herda = HERDA_RAZOR.search(t)
        juntar(a.stem, params, captura, herda.group(1).split(".")[-1].split("<")[0] if herda else None,
               {g.lower() for g in TIPO_GENERICO.findall(t)})
    razor = set(comps)
    for a in arquivos(raiz, "*.cs"):
        t = a.read_text(encoding="utf-8")
        classes_ = list(CLASSE_CS.finditer(t))
        for i, m in enumerate(classes_):
            nome = m.group("nome")
            fim = classes_[i + 1].start() if i + 1 < len(classes_) else len(t)
            corpo = t[m.start():fim]
            parcial = re.search(r"\bpartial\s+class\s+" + re.escape(nome) + r"\b", t) is not None
            base = (m.group("base") or "").split(".")[-1] or None
            if nome in razor and parcial:
                params, captura = _parametros(corpo)
                juntar(nome, params, captura, base, set())
            elif nome not in razor and (base in BASES_DO_FRAMEWORK or "[Parameter" in corpo):
                params, captura = _parametros(corpo)
                juntar(nome, params, captura, base, set())
    return comps


def aceitos(nome: str, comps: dict[str, Componente], visto: set[str] | None = None) -> set[str] | None:
    """Os nomes de atributo que o componente aceita; None = aceita qualquer um (captura, ou base que não sabemos ler)."""
    visto = visto or set()
    c = comps.get(nome)
    if c is None or nome in visto:
        return None
    visto.add(nome)
    if c.captura:
        return None
    nomes = set(c.parametros) | c.genericos
    if c.base and c.base != nome:
        if c.base in comps:
            herdados = aceitos(c.base, comps, visto)
        elif c.base in BASES_DO_FRAMEWORK:
            herdados = BASES_DO_FRAMEWORK[c.base]
        else:
            return None  # base de fora que o script não lê: não acusa
        if herdados is None:
            return None
        nomes |= herdados
    return nomes


ABRE_COMPONENTE = re.compile(r"<(?P<nome>(?:[\w]+\.)*[A-Z]\w*)(?=[\s/>])")
NOME_DE_ATRIBUTO = re.compile(r"@?[A-Za-z_][\w\-.]*(?::[\w\-]+)?")


def atributos_da_marca(t: str, i: int) -> list[tuple[str, int]] | None:
    """Os atributos (nome, posição) da marca que começa em t[i] ("<Nome"), até o ">" de fora das aspas e dos parênteses.
    None se não for marca (um genérico do C#, como List<Opcao>)."""
    m = ABRE_COMPONENTE.match(t, i)
    j = m.end()
    nomes = []
    while j < len(t):
        while j < len(t) and t[j].isspace():
            j += 1
        if j >= len(t):
            return None
        if t[j] == ">" or t.startswith("/>", j):
            return nomes
        n = NOME_DE_ATRIBUTO.match(t, j)
        if not n:
            return None
        nomes.append((n.group(0), j))
        j = n.end()
        k = j
        while k < len(t) and t[k] in " \t":
            k += 1
        if k < len(t) and t[k] == "=":
            k += 1
            while k < len(t) and t[k] in " \t":
                k += 1
            if k < len(t) and t[k] in "\"'":
                j = fim_do_valor(t, k)
                if j < 0:
                    return None
            elif t.startswith("@(", k):
                j = fecha(t, k + 1, "(", ")")
            else:
                v = re.match(r"[^\s>]+", t[k:])
                j = k + (v.end() if v else 0)
    return None


def fim_do_valor(t: str, k: int) -> int:
    """t[k] é a aspa que abre o valor; devolve o índice logo depois da que fecha. Dentro de parênteses é C#
    (Valor="@(x ? "a" : "b")", OnClick="() => Ir("y")"): as aspas de lá não fecham o valor."""
    aspa, prof, i = t[k], 0, k + 1
    while i < len(t):
        c = t[i]
        if c == "(":
            prof += 1
        elif c == ")":
            prof = max(0, prof - 1)
        elif c == '"' and prof > 0:
            i = fim_do_texto_csharp(t, i)
            continue
        elif c == aspa and prof == 0:
            return i + 1
        elif c == "\n" and prof == 0 and aspa == "'":
            return -1
        i += 1
    return -1


def conferir_atributo_solto(raiz: Path) -> list[Achado]:
    comps = indice_de_componentes(raiz)
    achados = []
    for a in arquivos(raiz, "*.razor"):
        t = sem_comentarios(a.read_text(encoding="utf-8"))
        linhas = a.read_text(encoding="utf-8").splitlines()
        for m in ABRE_COMPONENTE.finditer(t):
            nome = m.group("nome").split(".")[-1]
            ok = aceitos(nome, comps)
            if ok is None:
                continue
            attrs = atributos_da_marca(t, m.start())
            if attrs is None:
                continue
            for atr, pos in attrs:
                base = atr.split(":")[0]
                if base.lower() in DIRETIVAS:
                    continue
                if base.startswith("@bind"):
                    # @bind-Valor pede Valor e ValorChanged; @bind sozinho, Value.
                    alvo = base[len("@bind-"):] if base.startswith("@bind-") else "value"
                    if alvo.lower() in ok:
                        continue
                    chave = alvo
                elif base == "@attributes":
                    chave = "@attributes"
                else:
                    chave = base.lstrip("@")
                    if chave.lower() in ok:
                        continue
                n = linha_de(t, pos)
                if justificada(linhas, n, PADRAO_JUSTIFICADO):
                    continue
                achados.append(Achado("atributo-solto", rel(raiz, a), n, f"<{nome} {atr}",
                                      f"{nome} não tem parâmetro \"{chave}\" nem [Parameter(CaptureUnmatchedValues = true)]: a tela cai "
                                      "ao desenhar. Ponha o CaptureUnmatchedValues (+ @attributes no elemento de fora) ou tire o atributo"))
    return achados


# ───────────────────────── Juntar ─────────────────────────

def conferir(raiz: Path) -> list[Achado]:
    return (conferir_css(raiz) + conferir_razor(raiz) + conferir_partes_de_tela(raiz) + conferir_permissoes(raiz) + conferir_flutuante(raiz)
            + conferir_previa(raiz) + conferir_atributo_solto(raiz))


def ler_conhecidos() -> list[dict]:
    if not CONHECIDOS.exists():
        return []
    return json.loads(CONHECIDOS.read_text(encoding="utf-8")).get("conhecidos", [])


def principal(raiz: Path, usar_conhecidos: bool = True) -> int:
    achados = conferir(raiz)
    conhecidos = ler_conhecidos() if usar_conhecidos else []
    sem_motivo = [c for c in conhecidos if not c.get("motivo") or not c.get("dono")]
    if sem_motivo:
        print(f"tools/padroes-conhecidos.json: {len(sem_motivo)} item(ns) sem dono ou motivo — exceção sem motivo não vale.")
        return 1
    chaves = {(c["regra"], c["arquivo"], c["trecho"]) for c in conhecidos}
    novos = [a for a in achados if a.chave() not in chaves]
    achados_chaves = {a.chave() for a in achados}
    corrigidos = [c for c in conhecidos if (c["regra"], c["arquivo"], c["trecho"]) not in achados_chaves]
    for a in novos:
        print(f"{a.arquivo}:{a.linha}: [{a.regra}] {a.explicacao}\n    {a.trecho}")
    if corrigidos:
        print(f"Já corrigidos ({len(corrigidos)}): tire de tools/padroes-conhecidos.json (aviso, não reprova):")
        for c in corrigidos[:10]:
            print(f"  - [{c['regra']}] {c['arquivo']}: {c['trecho']}")
        if len(corrigidos) > 10:
            print(f"  … e mais {len(corrigidos) - 10}.")
    if novos:
        por_regra: dict[str, int] = {}
        for a in novos:
            por_regra[a.regra] = por_regra.get(a.regra, 0) + 1
        resumo = ", ".join(f"{r} {n}" for r, n in sorted(por_regra.items()))
        print(f"Padrões: {len(novos)} problema(s) novo(s) ({resumo}). Lição 40 em docs/qualidade/licoes-do-ci.md: corrija, ou "
              "justifique na linha (palavra-tecnica-justificada: / padrao-justificado: <por quê>).")
        return 1
    print(f"Padrões: nada novo ({len(achados)} conhecido(s) em tools/padroes-conhecidos.json, com dono e motivo).")
    return 0


def provar() -> int:
    """Cada pasta em tools/padroes-provas/<regra>/ planta um erro dessa regra (src/…); o conferidor tem de reprovar com ela.
    A pasta "limpo" não pode reprovar (o certo não vira falso alarme)."""
    falhas = 0
    for pasta in sorted(p for p in PROVAS.iterdir() if p.is_dir()):
        achados = conferir(pasta)
        regras = {a.regra for a in achados}
        if pasta.name == "limpo":
            ok = not achados
            detalhe = "nenhum achado" if ok else "; ".join(f"[{a.regra}] {a.arquivo}:{a.linha} {a.trecho}" for a in achados)
        else:
            ok = regras == {pasta.name}
            detalhe = f"reprovou com {sorted(regras) or 'nada'}"
        print(f"{'ok ' if ok else 'FALHOU'} {pasta.name}: {detalhe}")
        falhas += 0 if ok else 1
    print("Prova negativa: " + ("todas as regras reprovam o erro plantado e o certo passa." if not falhas else f"{falhas} falha(s)."))
    return 1 if falhas else 0


if __name__ == "__main__":
    if "--json" in sys.argv:  # todos os achados (sem a lista de conhecidos), para montar ou revisar tools/padroes-conhecidos.json
        r = Path(sys.argv[sys.argv.index("--raiz") + 1]).resolve() if "--raiz" in sys.argv else RAIZ_DO_REPO
        print(json.dumps([a.__dict__ for a in conferir(r)], ensure_ascii=False, indent=1))
        sys.exit(0)
    if "--provar" in sys.argv:
        sys.exit(provar())
    raiz = Path(sys.argv[sys.argv.index("--raiz") + 1]).resolve() if "--raiz" in sys.argv else RAIZ_DO_REPO
    codigo = principal(raiz, usar_conhecidos=raiz == RAIZ_DO_REPO)
    if raiz == RAIZ_DO_REPO and PROVAS.exists() and "--sem-prova" not in sys.argv:
        codigo = max(codigo, provar())
    sys.exit(codigo)
