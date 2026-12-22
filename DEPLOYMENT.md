# Instalação e operação da edição Local

## Preparação

O destino é Windows Server x64, IIS e [ASP.NET Core Hosting Bundle .NET 10](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/in-process-hosting?view=aspnetcore-10.0). Instalar o IIS antes do Hosting Bundle e reiniciar os serviços segundo o procedimento de manutenção do ambiente. Manter o runtime atualizado. A publicação depende do runtime instalado. O destino dispensa SDK, NuGet e acesso à Internet para operar a API.

1. Obter o ZIP e o respetivo SHA-256 por um canal autorizado. Comparar `Get-FileHash -Algorithm SHA256 -LiteralPath $zip` com o valor confirmado na origem. O checksum verifica integridade, sem autenticar o autor.
2. Extrair para uma pasta nova e exclusiva da versão. Conservar código, `web.config`, `Data` e bibliotecas juntos. Não sobrepor uma instalação anterior.
3. Criar uma application pool dedicada, x64, com **No Managed Code** e um único processo. Conceder apenas leitura e execução na aplicação e leitura nos dados. Usar uma pasta externa exclusiva para logs com permissão de escrita, rotação e remoção. Separar a configuração da aplicação e dos logs.
4. Criar um site IIS com essa pool e a pasta extraída, alojamento *in-process*, apenas binding HTTPS e certificado válido e de confiança. Exigir SSL. Desativar a listagem de diretórios e a autenticação Basic e Windows do IIS. Ativar Anonymous no IIS para entregar o cabeçalho à aplicação, que exige Basic em todas as rotas.
5. Restringir a firewall e definir a lista de redes autorizadas na aplicação. Utilizar ligação direta ao IIS. Evitar proxies que ocultem o endereço do cliente. Manter o registo de cabeçalhos, query strings, utilizadores e rastreio de pedidos desativado também no servidor Web.

## Configuração da identidade e do serviço

Copiar `local.example.json` para uma pasta protegida fora da raiz Web. Conceder leitura à identidade da pool e reservar escrita para administração. Definir `LOCAL_CONFIG_FILE` na pool com o caminho absoluto do ficheiro. O exemplo distribuído está vazio e não é carregado automaticamente.

Em alternativa, usar variáveis de ambiente da pool. Cada variável definida prevalece sobre o campo correspondente no ficheiro. Preencher o grupo JSON `Local` com os mesmos nomes sem o prefixo `Local__`. Aplicar alterações com paragem e arranque da pool. Nunca colocar segredos em `web.config`, no repositório, em argumentos ou no ZIP.

| Variável | Regra |
| --- | --- |
| `Local__Email` | Endereço técnico obrigatório, sem espaços, até 254 caracteres. Comparação sem distinção entre maiúsculas e minúsculas |
| `Local__Token` | Obrigatório, 32 a 256 caracteres ASCII visíveis sem espaços. Usar um segredo aleatório gerado fora da API, com pelo menos 32 bytes de entropia antes da codificação. Comparação exata |
| `Local__LogDirectory` | Caminho absoluto obrigatório de uma pasta protegida fora da aplicação |
| `Local__AllowedNetworks` | Prefixos IPv4 ou IPv6 em CIDR separados por vírgulas. Vazio permite apenas loopback. Uma lista substitui esse valor por omissão. O prefixo `/0` é recusado |
| `Local__RequestsPerMinute` | De 1 a 100 000 por endereço e por processo, por omissão 300. Janela fixa de um minuto, sem fila, incluindo erros de autenticação e sondas |
| `Local__ActiveDataset` | Por omissão `CAOP2025`. Usar `CAOP` e quatro dígitos, com sufixo alfanumérico opcional após hífen |

A aplicação recusa arrancar com identidade ausente ou inválida. Para rotação, suspender os pedidos, substituir o segredo na configuração protegida e no consumidor autorizado, reiniciar e confirmar que o valor anterior recebe 401. Não há sessões, emissão de tokens ou período de sobreposição.

## Arranque e aceitação

Na pasta extraída, executar `.\ReverseGeocodeApi.Local.exe --validate-dataset`. O comando de validação não inicia HTTP nem exige credenciais de serviço. Lê apenas a seleção de edição da configuração disponível nesse processo. Uma consola de administração não herda automaticamente as variáveis da pool. Confirmar o identificador, a contagem e código de saída zero.

Iniciar o site. A primeira chamada pode desencadear o arranque da pool. Utilizar um cliente HTTPS com validação normal do certificado e credenciais obtidas por canal protegido.

| Sonda autenticada | Interpretação |
| --- | --- |
| `GET /health` | HTTP 200 enquanto o processo responde, incluindo durante a carga ou falha da CAOP |
| `GET /health/ready` | HTTP 200 apenas com o índice pronto. HTTP 503 durante a carga ou após uma falha |

Ambas devolvem `status` (`loading`, `ready` ou `failed`), `live`, `ready`, `loaded`, `version`, `timeUtc`, `dataset`, `records`, `datasetCreatedAtUtc` e `referenceDate`. Até à ativação, a edição e as datas são nulas, a contagem é zero e as rotas de dados devolvem 503. Monitorizar a prontidão com intervalo compatível com o limite de pedidos.

Confirmar `CAOP2025`, 3 049 registos e `2025-12-31`. Repetir os [três pedidos de referência](README.md) e comparar o código `060225` e os cabeçalhos da edição. Confirmar 401 sem Basic e rejeição de origens fora da lista. Repetir com saída para a Internet bloqueada no ambiente de aceitação.

Os logs JSON são locais, em ficheiros `api-*.log`, com rotação diária ou aos 16 MiB e retenção máxima de 14 ficheiros. Verificar espaço livre, criação e permissões. Os eventos incluem operação, estado HTTP, contagem carregada ou classe da falha. Não ativar recolha de cabeçalhos ou corpo. Se a carga falhar, verificar permissões e integridade e repetir a validação antes de reiniciar.

## Atualizar a aplicação ou a CAOP

1. Manter a versão anterior, a sua configuração protegida e a pasta de dados intactas. Para atualizar o programa, preparar a nova versão noutra pasta. Para mudar só a CAOP, criar uma nova pasta `Data/<edição>` com nome distinto. Nunca editar a edição ativa.
2. Confirmar a proveniência e o checksum por canal independente. Usar o `metadata.json` fornecido como modelo. O identificador deve coincidir com a pasta. Registar `referenceDate`, `createdAtUtc` em UTC, `srs.targetEpsg` 4326 e `coordinateOrder` (`LatLon` na edição incluída ou `LonLat`). Os valores `counts.featuresSeen` e `counts.rowsWritten` têm de coincidir, sem geometrias descartadas. `output.sha256` identifica os bytes comprimidos de `output.tsvGz`.
3. O ficheiro `freguesias.tsv.gz` contém texto UTF-8 com sete colunas separadas por tabulações, por esta ordem — `DICOFRE`, `FREGUESIA`, `CONCELHO`, `DISTRITO`, `AREA_HA`, `DESCRICAO`, `WKT_4326`. Manter a ordem oficial das linhas e geometrias completas.
4. Numa sessão de validação separada, definir `Local__ActiveDataset` apenas para o processo com o identificador candidato e executar o validador na pasta da aplicação candidata. Conferir a data, a contagem, códigos e pontos conhecidos com a fonte oficial. Perante qualquer falha, cancelar sem alterar a pool.
5. Suspender tráfego, drenar pedidos e parar a pool. Selecionar a pasta de aplicação e a edição validadas na configuração protegida. Iniciar a pool, confirmar prontidão e repetir os testes dos três contratos. Reabrir tráfego apenas após confirmação. Evitar reciclagem sobreposta, incluindo entre réplicas.
6. Para recuperar, manter o tráfego suspenso, parar a pool, repor a pasta e a configuração anteriores, reiniciar e verificar prontidão, versão, data e resultados de referência antes de reabrir. Nunca misturar ficheiros entre versões.
