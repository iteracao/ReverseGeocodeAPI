# ReverseGeocodeAPI Local — manutenção

## Origem e âmbito

Branch `feature/local-deployment`, criado da tag Cloud `v1.0.9`, commit `1ab4c4d2ab2db8ab52e2d5776e2d2b94931e8191`. A sequência Local começa em `1.0.0` com tags `local-vX.Y.Z`. Preservar `master` e as tags Cloud. Nunca reutilizar a numeração Cloud para identificar uma distribuição Local.

## Decisões de arquitetura

- ASP.NET Core e .NET 10 com rotas mínimas, sem portal, cookies, OAuth, gestão de utilizadores, persistência de identidades, SQLite ou dependências de serviços externos. Apenas NetTopologySuite, Serilog e Serilog.Sinks.File no grafo NuGet da aplicação.
- `Program.cs` lê configuração externa e prepara logs. `LocalApplication` aplica HTTPS, restrição de rede, limite por origem e autenticação. `LocalAccess` compara resumos de comprimento fixo em tempo constante. A configuração só é lida no arranque.
- `EditionLoader` constrói uma edição candidata em segundo plano e só publica a referência completa após validação. Uma falha deixa a prontidão negativa. Não há recarregamento automático, cache por rota ou seleção de edição pelo cliente.
- `CaopDatasetService` verifica metadados, SHA-256, contagem, relações administrativas, unicidade, eixos e validade geométrica. Converte a ordem dos eixos uma única vez. A pesquisa espacial usa STRtree, `Covers` e desempate pela ordem de origem. O dicionário DICOFRE aponta para os mesmos registos e a listagem reutiliza os objetos administrativos.
- `ParishFeature` escreve GeoJSON diretamente a partir da geometria indexada, sem a simplificar ou duplicar a árvore de coordenadas. Manter DICOFRE textual e validar polígonos, componentes separados e anéis interiores.
- IIS *in-process* gere ciclo de vida, HTTPS e isolamento. Uma segunda modalidade como serviço Windows exigiria outro processo de instalação, recuperação e gestão de certificados sem benefício identificado para este destino.

## Desenvolvimento e distribuição

Usar Windows x64, SDK .NET 10 e PowerShell 7.4 ou posterior. Executar na raiz do repositório.

```powershell
pwsh -NoProfile -File ./scripts/ci.ps1
pwsh -NoProfile -File ./scripts/package.ps1
```

A CI restaura, compila em Release com avisos tratados como erros, executa a regressão e verifica vulnerabilidades, pacotes descontinuados e a lista de dependências admitidas. A auditoria inclui dependências transitivas e exige acesso ao catálogo NuGet durante a construção.

As versões principais mais recentes de Microsoft.AspNetCore.TestHost e Microsoft.Bcl.AsyncInterfaces pertencem à linha 11. Manter o primeiro alinhado com o ASP.NET Core 10. O segundo é uma dependência transitiva do xUnit. Nenhum integra a distribuição.

O empacotamento publica para `win-x64`, confere a versão e os ficheiros admitidos, extrai o ZIP num diretório temporário e compara os hashes. `verify-package.ps1` valida a CAOP e inicia o executável com credenciais e certificado efémeros em loopback. Verifica TLS, acesso, prontidão, contratos e privacidade dos logs. Apenas numa máquina de teste com inspeção TLS local, `-InspectedLoopback` permite fixar o certificado reemitido após uma primeira ligação anónima com nome aleatório e SAN de loopback. A opção é recusada na CI e não existe na API.

A workflow `local.yml` executa CI em push e pedidos de integração do branch Local. Um push para `feature/local-deployment` ou para uma tag `local-vX.Y.Z` com versão coincidente executa também Package após a aprovação da CI. Os pedidos de integração executam apenas a CI. A execução manual depende da disponibilidade da workflow no branch predefinido. Os artefactos são o ZIP e o respetivo SHA-256 em `artifacts/`. Sem deployment automático.

## Revisão obrigatória

Antes de commit, push ou distribuição, rever o diff e os novos ficheiros, configuração, exemplos, logs e conteúdo integral do pacote. Excluir propostas, dados operacionais, caminhos privados, credenciais e identidades. Nunca publicar em caso de dúvida. Testar uma instalação isolada, a troca controlada de cartografia e a recuperação segundo [DEPLOYMENT.md](DEPLOYMENT.md).
