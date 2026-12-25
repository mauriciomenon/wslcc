<div align="center">
  <img src="src/WSLCC.App/Assets/AppIcon.png" alt="WSLCC" width="120" />
  <p><strong>WSLCC | Fork em portugues (pt-BR), com correcoes e recursos proprios</strong></p>
  <h1><a href="https://github.com/iwvw/wslcc">Projeto original: iwvw/wslcc</a></h1>
  <p>O WSLCC foi desenvolvido por iwvw e pelos colaboradores do projeto original. Este fork traduz a interface e a documentacao para portugues do Brasil e ingles, corrige defeitos e acrescenta recursos.</p>
  <p>Idiomas do aplicativo: portugues (pt-BR), English, 简体中文</p>
</div>

[Portugues (Brasil)](README.md) | [English](README.en.md) | [简体中文](README.zh-CN.md)

## Por que a release do fork recompila tres DLLs do SQLite

O WSLCC usa o pacote `Microsoft.Data.Sqlite` 10.0.11 para gravar dados locais, como a preferencia de idioma. Esse pacote usa o SQLitePCLRaw 2.1.12 para chamar o SQLite. Ao inspecionar os arquivos distribuidos pelo NuGet, encontramos o caminho da pasta de compilacao do mantenedor em tres DLLs. [Codigo do SQLitePCLRaw 2.1.12](https://github.com/ericsink/SQLitePCL.raw/tree/v2.1.12)

| Arquivo | Funcao no aplicativo |
| --- | --- |
| `SQLitePCLRaw.core.dll` | Fornece a interface .NET usada para chamar o SQLite. |
| `SQLitePCLRaw.provider.e_sqlite3.dll` | Encaminha essas chamadas para a biblioteca nativa `e_sqlite3.dll`. |
| `SQLitePCLRaw.batteries_v2.dll` | Seleciona e inicializa esse provedor quando o aplicativo usa o SQLite. |

O caminho estava no registro de depuracao **CodeView** de cada DLL. Ele indica ao depurador onde procurar o arquivo de simbolos `.pdb` usado na compilacao. Esse registro foi gravado antes de o WSLCC baixar a dependencia. O arquivo de banco e os dados de quem usa o aplicativo ficam separados desses metadados.

A distribuicao deste fork evita publicar caminhos pessoais de compilacao. Para a release Windows x64, recompilamos essas tres DLLs a partir do codigo da mesma versao. A biblioteca nativa `e_sqlite3.dll` continua sendo a do pacote original. As notas da release identificam o codigo usado e incluem os hashes SHA-256 para conferir os arquivos baixados. [Releases deste fork](https://github.com/mauriciomenon/wslcc/releases)

**Origem e verificacao.** Usamos a tag `v2.1.12` do SQLitePCLRaw e mapeamos os caminhos da compilacao para o prefixo neutro `/_/`. Conferimos o nome, a versao de assembly `2.1.12.3116`, a chave publica usada para identificar cada assembly e as assinaturas da API publica e protegida. No teste do ZIP, o WSLCC abriu um banco temporario, salvou `pt-BR` ao trocar o idioma e reabriu em portugues. O SQLite retornou `ok` na verificacao de integridade desse banco. Uma compilacao comum a partir do repositorio continua usando as DLLs do NuGet. [Commit usado na recompilacao](https://github.com/ericsink/SQLitePCL.raw/commit/ca835d21508bff43121c65081035840ac5006c4c)

O WSLCC original usa a licenca MIT, com copyright de DSUK (2026). As tres DLLs recompiladas usam a licenca Apache 2.0 do SQLitePCLRaw. As licencas acompanham o pacote na pasta `licenses`. [Licenca do WSLCC](LICENSE) | [Licenca do SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw/blob/v2.1.12/LICENSE.TXT)

## Idioma da interface

Neste fork, abra **Configuracoes > Aparencia > Idioma** para seguir o idioma do sistema ou escolher ingles, portugues do Brasil ou chines simplificado. Encerre o WSLCC pelo icone da bandeja e abra o aplicativo novamente para aplicar a mudanca.

Consulte a [documentacao do projeto original](https://github.com/iwvw/wslcc/tree/main/docs).

## Documentacao do projeto original

As secoes abaixo traduzem o README de iwvw/wslcc. [Ler o README original em chines](https://github.com/iwvw/wslcc#readme)

O WSLCC e um gerenciador de containers WSL (wslc) para Windows. Gerencie imagens, containers, projetos Compose, volumes e logs pela interface grafica que usa a WSL Container API da Microsoft e a CLI wslc.

## Recursos

- **Painel.** Consulte o estado do ambiente, as cotas de recursos e as sessoes ativas. Abra o terminal de uma sessao com um clique.
- **WSL.** Liste as distribuicoes e abra o terminal, os arquivos ou os processos de cada uma. Encerre, compacte o disco, exporte, importe, instale ou exclua uma distribuicao. O painel mostra o uso atual de memoria e CPU de containers e distribuicoes.
- **Containers.** Liste os containers com os icones obtidos automaticamente dos sites, consulte detalhes e uso de recursos, inicie, pare, reinicie ou remova containers. Abra as portas expostas no navegador, acesse um terminal e copie arquivos com a opcao de seguir links simbolicos. Consulte os logs por quantidade de linhas finais, com marcas de tempo ou por intervalo. Crie containers com volumes, montagens, variaveis de ambiente, verificacoes de integridade, aliases de rede e limites de recursos.
- **Compose.** Implante, edite, reconstrua, pare e remova projetos. Acompanhe cada etapa da implantacao e seus logs. Reutilize as imagens locais ou baixe as versoes mais recentes.
- **Imagens.** Consulte detalhes, digests e camadas intermediarias. Veja o historico de downloads, baixe todas as tags, remova imagens especificas ou limpe as imagens sem uso.
- **Volumes.** Gerencie volumes montados e remova os que estao sem uso.
- **Redes.** Liste, inspecione, crie e remova redes. Conecte ou desconecte containers e remova redes sem uso.
- **Eventos.** Consulte o historico de eventos do ciclo de vida de containers e redes ou acompanhe os eventos em tempo real.
- **Limpeza.** Remova containers, imagens, volumes e redes sem uso com um clique.
- **Logs e auditoria.** Consulte os logs dos containers e o registro das operacoes.
- **Minipainel.** Clique com o botao esquerdo no icone da bandeja para abrir o painel no canto inferior direito. Consulte o estado dos containers, inicie, pare ou reinicie um container, abra portas expostas e inicie ou pare a sessao wslc. Deslize para baixo para recolher o painel.
- **Relatos de erros.** Copie os dados de diagnostico e abra uma issue no GitHub com um clique.
- **Configuracoes.** Configure a sessao no arquivo oficial `settings.yaml` do wslc, defina um espelho do registro de imagens, escolha o tema e o material de fundo ou inicie o aplicativo minimizado na bandeja. As opcoes aparecem em cartoes agrupados no estilo do Windows 11.
- **Uso de memoria.** Ao ocultar o WSLCC na bandeja, o aplicativo libera as paginas da janela principal. A memoria residente do processo pode cair para cerca de 40 MB.

## Requisitos

- Windows 10 ou 11 (x64).
- CLI WSL Containers da Microsoft, ja disponivel para uso geral. Atualize o WSL com `wsl --update`. [Documentacao do WSL Containers](https://github.com/MicrosoftDocs/wsl/blob/main/WSL/wsl-container.md)
- SDK do .NET 10 para compilar o projeto.
- A edicao dependente de framework tambem exige o .NET 10 Desktop Runtime e o Windows App Runtime 2.4. A edicao autocontida inclui os runtimes.

## Compilacao

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Na primeira compilacao, o script baixa o pacote do SDK `Microsoft.WSL.Containers` para `nuget-packages/`. A Microsoft distribui esse pacote exclusivamente pelas releases de microsoft/WSL no GitHub. Tambem e possivel executar `scripts/fetch-wslc-sdk.ps1` manualmente.

## Empacotamento e releases

- **Autocontida.** Esta edicao e maior, inclui o runtime do .NET e pode ser executada logo apos a extracao.
- **Dependente de framework.** Esta edicao e menor e usa o .NET 10 Desktop Runtime e o Windows App Runtime 2.4 instalados no sistema.

```powershell
# Autocontida (padrao)
powershell -ExecutionPolicy Bypass -File publish.ps1

# Dependente de framework
powershell -ExecutionPolicy Bypass -File publish.ps1 -Framework
```

Cada comando gera um ZIP que contem o aplicativo em uma unica pasta. Extraia o arquivo e execute o WSLCC. Acrescente `-InnoSetup` para gerar tambem o instalador da edicao escolhida.

O envio de uma tag com o padrao `v*` aciona o fluxo do GitHub Actions que compila o projeto e cria uma release com os seguintes arquivos.

| Edicao | Arquivo ZIP | Instalador |
| --- | --- | --- |
| Autocontida | `WSLCC-win-x64.zip` | `WSLCC-Setup.exe` |
| Dependente de framework | `WSLCC-win-x64-framework.zip` | `WSLCC-Setup-framework.exe` |

Neste fork a atualizacao por dentro do aplicativo esta desligada: ela procura as releases do projeto original, e o instalador de la substitui a copia instalada do fork. Baixe as versoes novas na pagina de [releases deste fork](https://github.com/mauriciomenon/wslcc/releases).

## Colaboradores

- Design do icone do aplicativo por [lemonno2333](https://github.com/lemonno2333).
- Desenvolvimento do projeto por [DSUK](https://github.com/iwvw).

## Comunidade

- Discussoes sobre tecnologia no [Linux.do](https://linux.do).

## Licenca

O WSLCC usa a [licenca MIT](LICENSE).
