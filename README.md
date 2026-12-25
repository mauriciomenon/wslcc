<div align="center">
  <img src="src/WSLCC.App/Assets/AppIcon.png" alt="WSLCC" width="120" />
  <p><strong>WSLCC | Fork em português (pt-BR), com correções e recursos próprios</strong></p>
  <h1><a href="https://github.com/iwvw/wslcc">Projeto original: iwvw/wslcc</a></h1>
  <p>O WSLCC foi desenvolvido por iwvw e pelos colaboradores do projeto original. Este fork traduz a interface e a documentação para português do Brasil e inglês, corrige defeitos e acrescenta recursos.</p>
  <p>Idiomas do aplicativo: português (pt-BR), English, 简体中文</p>
</div>

[Português (Brasil)](README.md) | [English](README.en.md) | [简体中文](README.zh-CN.md)

## Por que a release do fork recompila três DLLs do SQLite

O WSLCC usa o pacote `Microsoft.Data.Sqlite` 10.0.11 para gravar dados locais, como a preferência de idioma. Esse pacote usa o SQLitePCLRaw 2.1.12 para chamar o SQLite. Ao inspecionar os arquivos distribuidos pelo NuGet, encontramos o caminho da pasta de compilação do mantenedor em três DLLs. [Código do SQLitePCLRaw 2.1.12](https://github.com/ericsink/SQLitePCL.raw/tree/v2.1.12)

| Arquivo | Função no aplicativo |
| --- | --- |
| `SQLitePCLRaw.core.dll` | Fornece a interface .NET usada para chamar o SQLite. |
| `SQLitePCLRaw.provider.e_sqlite3.dll` | Encaminha essas chamadas para a biblioteca nativa `e_sqlite3.dll`. |
| `SQLitePCLRaw.batteries_v2.dll` | Seleciona e inicializa esse provedor quando o aplicativo usa o SQLite. |

O caminho estava no registro de depuração **CodeView** de cada DLL. Ele indica ao depurador onde procurar o arquivo de símbolos `.pdb` usado na compilação. Esse registro foi gravado antes de o WSLCC baixar a dependencia. O arquivo de banco e os dados de quem usa o aplicativo ficam separados desses metadados.

A distribuição deste fork evita publicar caminhos pessoais de compilação. Para a release Windows x64, recompilamos essas três DLLs a partir do código da mesma versão. A biblioteca nativa `e_sqlite3.dll` continua sendo a do pacote original. As notas da release identificam o código usado e incluem os hashes SHA-256 para conferir os arquivos baixados. [Releases deste fork](https://github.com/mauriciomenon/wslcc/releases)

**Origem e verificação.** Usamos a tag `v2.1.12` do SQLitePCLRaw e mapeamos os caminhos da compilação para o prefixo neutro `/_/`. Conferimos o nome, a versão de assembly `2.1.12.3116`, a chave pública usada para identificar cada assembly e as assinaturas da API pública e protegida. No teste do ZIP, o WSLCC abriu um banco temporário, salvou `pt-BR` ao trocar o idioma e reabriu em português. O SQLite retornou `ok` na verificação de integridade desse banco. Uma compilação comum a partir do repositorio continua usando as DLLs do NuGet. [Commit usado na recompilação](https://github.com/ericsink/SQLitePCL.raw/commit/ca835d21508bff43121c65081035840ac5006c4c)

O WSLCC original usa a licença MIT, com copyright de DSUK (2026). As três DLLs recompiladas usam a licença Apache 2.0 do SQLitePCLRaw. As licenças acompanham o pacote na pasta `licenses`. [Licença do WSLCC](LICENSE) | [Licença do SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw/blob/v2.1.12/LICENSE.TXT)

## Idioma da interface

Neste fork, abra **Configurações > Aparência > Idioma** para seguir o idioma do sistema ou escolher inglês, português do Brasil ou chinês simplificado. Encerre o WSLCC pelo ícone da bandeja e abra o aplicativo novamente para aplicar a mudança.

Consulte a [documentação do projeto original](https://github.com/iwvw/wslcc/tree/main/docs).

## Documentação do projeto original

As seções abaixo traduzem o README de iwvw/wslcc. [Ler o README original em chinês](https://github.com/iwvw/wslcc#readme)

O WSLCC é um gerenciador de containers WSL (wslc) para Windows. Gerencie imagens, containers, projetos Compose, volumes e logs pela interface gráfica que usa a WSL Container API da Microsoft e a CLI wslc.

## Recursos

- **Painel.** Consulte o estado do ambiente, as cotas de recursos e as sessões ativas. Abra o terminal de uma sessão com um clique.
- **WSL.** Liste as distribuições e abra o terminal, os arquivos ou os processos de cada uma. Encerre, compacte o disco, exporte, importe, instale ou exclua uma distribuição. O painel mostra o uso atual de memória e CPU de containers e distribuições.
- **Containers.** Liste os containers com os ícones obtidos automaticamente dos sites, consulte detalhes e uso de recursos, inicie, pare, reinicie ou remova containers. Abra as portas expostas no navegador, acesse um terminal e copie arquivos com a opção de seguir links simbólicos. Consulte os logs por quantidade de linhas finais, com marcas de tempo ou por intervalo. Crie containers com volumes, montagens, variáveis de ambiente, verificações de integridade, aliases de rede e limites de recursos.
- **Compose.** Implante, edite, reconstrua, pare e remova projetos. Acompanhe cada etapa da implantação e seus logs. Reutilize as imagens locais ou baixe as versões mais recentes.
- **Imagens.** Consulte detalhes, digests e camadas intermediarias. Veja o histórico de downloads, baixe todas as tags, remova imagens específicas ou exclua as imagens pendentes (sem nome).
- **Volumes.** Gerencie volumes montados e remova os que estão sem uso.
- **Redes.** Liste, inspecione, crie e remova redes. Conecte ou desconecte containers e remova redes sem uso.
- **Eventos.** Consulte o histórico de eventos do ciclo de vida de containers e redes ou acompanhe os eventos em tempo real.
- **Limpeza.** Remova containers, imagens, volumes e redes sem uso com um clique.
- **Logs e auditoria.** Consulte os logs dos containers e o registro das operações.
- **Minipainel.** Clique com o botão esquerdo no ícone da bandeja para abrir o painel no canto inferior direito. Consulte o estado dos containers, inicie, pare ou reinicie um container, abra portas expostas e inicie ou pare a sessão wslc. Deslize para baixo para recolher o painel.
- **Relatos de erros.** Copie os dados de diagnóstico e abra uma issue no GitHub com um clique.
- **Configurações.** Configure a sessão no arquivo oficial `settings.yaml` do wslc, defina um espelho do registro de imagens, escolha o tema e o material de fundo ou inicie o aplicativo minimizado na bandeja. As opções aparecem em cartões agrupados no estilo do Windows 11.
- **Uso de memória.** Ao ocultar o WSLCC na bandeja, o aplicativo libera as páginas da janela principal. A memória residente do processo pode cair para cerca de 40 MB.

## Requisitos

- Windows 10 ou 11 (x64).
- CLI WSL Containers da Microsoft, já disponível para uso geral. Atualize o WSL com `wsl --update`. [Documentação do WSL Containers](https://github.com/MicrosoftDocs/wsl/blob/main/WSL/wsl-container.md)
- SDK do .NET 10 para compilar o projeto.
- A edição dependente de framework também exige o .NET 10 Desktop Runtime e o Windows App Runtime 2.4. A edição autocontida inclui os runtimes.

## Compilação

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Na primeira compilação, o script baixa o pacote do SDK `Microsoft.WSL.Containers` para `nuget-packages/`. A Microsoft distribui esse pacote exclusivamente pelas releases de microsoft/WSL no GitHub. Também é possível executar `scripts/fetch-wslc-sdk.ps1` manualmente.

## Empacotamento e releases

- **Autocontida.** Esta edição é maior, inclui o runtime do .NET e pode ser executada logo após a extração.
- **Dependente de framework.** Esta edição é menor e usa o .NET 10 Desktop Runtime e o Windows App Runtime 2.4 instalados no sistema.

```powershell
# Autocontida (padrao)
powershell -ExecutionPolicy Bypass -File publish.ps1

# Dependente de framework
powershell -ExecutionPolicy Bypass -File publish.ps1 -Framework
```

Cada comando gera um ZIP que contem o aplicativo em uma única pasta. Extraia o arquivo e execute o WSLCC. Acrescente `-InnoSetup` para gerar também o instalador da edição escolhida.

O envio de uma tag com o padrão `v*` aciona o fluxo do GitHub Actions que compila o projeto e cria uma release com os seguintes arquivos.

| Edição | Arquivo ZIP | Instalador |
| --- | --- | --- |
| Autocontida | `WSLCC-win-x64.zip` | `WSLCC-Setup.exe` |
| Dependente de framework | `WSLCC-win-x64-framework.zip` | `WSLCC-Setup-framework.exe` |

Neste fork a atualização por dentro do aplicativo está desligada: ela procura as releases do projeto original, e o instalador de lá substitui a cópia instalada do fork. Baixe as versões novas na página de [releases deste fork](https://github.com/mauriciomenon/wslcc/releases).

## Colaboradores

- Design do ícone do aplicativo por [lemonno2333](https://github.com/lemonno2333).
- Desenvolvimento do projeto por [DSUK](https://github.com/iwvw).

## Comunidade

- Discussões sobre tecnologia no [Linux.do](https://linux.do).

## Licença

O WSLCC usa a [licença MIT](LICENSE).
