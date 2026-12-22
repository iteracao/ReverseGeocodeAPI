# ReverseGeocodeAPI Local 1.0.0

API para Windows x64 e .NET 10. Resolve coordenadas, lista freguesias e fornece limites administrativos de Portugal continental. Os três pedidos usam a mesma edição da [CAOP](https://www.dgterritorio.gov.pt/atividades/cartografia/cartografia-tematica/caop?language=pt). O pacote inclui a CAOP 2025 com 3 049 freguesias e data de referência de 31 de dezembro de 2025.

A edição Local deriva da baseline Cloud `v1.0.9` e tem versionamento independente. A aplicação funciona sem acesso à Internet, base de dados ou serviços externos. Para instalar, configurar a identidade técnica e verificar o arranque, consultar [Instalação e operação](DEPLOYMENT.md).

## Acesso

Todos os pedidos, incluindo os de monitorização, exigem HTTPS, rede autorizada e [HTTP Basic](https://www.rfc-editor.org/rfc/rfc7617). O cliente envia `Authorization: Basic base64(email:token)` com o par codificado em UTF-8. Obter ambos os valores de armazenamento protegido. Base64 é reversível. Nunca colocar credenciais na URL, nos logs ou em ficheiros de exemplos.

## Contratos

As três rotas de dados devolvem `X-CAOP-Dataset` e `X-CAOP-Reference-Date` quando a edição está pronta e o pedido foi autorizado. A data de referência cartográfica distingue-se do instante de criação do ficheiro. Tratar os códigos sempre como texto, incluindo `060225` e `0302FA`. Conservar os nomes completos e a acentuação.

### GET /api/v1/reverse-geocode

Usar `?lat=40.3479&lon=-8.5941`. Latitude entre −90 e 90 e longitude entre −180 e 180 em graus decimais WGS 84, com ponto decimal. Um ponto na fronteira pertence à primeira freguesia que o cobre pela ordem do ficheiro.

```json
{
  "dataset": "CAOP2025",
  "datasetCreatedAtUtc": "2026-03-05T14:27:35.1782843Z",
  "dicofre": "060225",
  "freguesia": "Cantanhede",
  "concelho": "Cantanhede",
  "distrito": "Coimbra",
  "areaHa": 4176.01,
  "descricao": "Cantanhede"
}
```

### GET /api/v1/parishes

Devolve um objeto JSON com `dataset` (texto), `count` (inteiro) e `items` (array completo sem paginação). Cada item contém exatamente estes quatro campos de texto. O exemplo representa um único elemento de `items`.

```json
{
  "dicofre": "060225",
  "freguesia": "Cantanhede",
  "concelho": "Cantanhede",
  "distrito": "Coimbra"
}
```

### GET /api/v1/parishes/{dicofre}/geometry

Exemplo real em `/api/v1/parishes/060225/geometry`. O código tem quatro algarismos seguidos de dois algarismos ou letras maiúsculas ASCII. A resposta é uma [Feature GeoJSON](https://www.rfc-editor.org/rfc/rfc7946) com tipo de conteúdo `application/geo+json`.

| Campo | Conteúdo |
| --- | --- |
| `type`, `id` | `Feature` e o código DICOFRE como texto |
| `properties` | Os quatro campos administrativos, `dataset` e `referenceDate` em formato `AAAA-MM-DD` |
| `geometry.type` | `Polygon` ou `MultiPolygon` |
| `geometry.coordinates` | Cada posição é `[longitude, latitude]` em graus WGS 84, com dados de origem em EPSG 4326 |

Num polígono, o primeiro anel fechado é exterior e os restantes são interiores. Um multipolígono contém uma lista de polígonos. A escrita mantém todos os vértices e orienta os anéis segundo a convenção GeoJSON. Para validar componentes separados, consultar `010935`. Para validar um anel interior, consultar `010945`.

### Respostas de erro

A aplicação devolve `application/problem+json` com `type`, `title`, `status`, `detail`, `instance`, `traceId`, `category` e `code`. Utilizar `code` para tomar decisões no cliente. O servidor Web pode rejeitar o pedido antes da aplicação.

| HTTP | Situação |
| --- | --- |
| 400 | `missing_lat`, `missing_lon`, `invalid_lat_range`, `invalid_lon_range` ou `invalid_dicofre` |
| 401 | Basic ausente, inválido ou credenciais incorretas. Inclui `WWW-Authenticate` |
| 403 | Transporte ou origem não autorizados |
| 404 | `outside_portugal`, `parish_not_found` ou rota inexistente |
| 405 | Método não admitido |
| 429 | Limite por endereço de origem atingido. Respeitar `Retry-After` em segundos |
| 500 | Erro interno |
| 503 | Motor indisponível. Verificar `/health/ready` antes de repetir |

## Operação e distribuição

`GET /health` verifica o processo. `GET /health/ready` verifica a edição ativa e devolve 503 com o estado enquanto não estiver pronta. Ver [instalação, atualização e recuperação](DEPLOYMENT.md), [notas da versão](RELEASE_NOTES.md) e [avisos de terceiros](THIRD_PARTY_NOTICES.md).

O código segue a licença em `license`. A cartografia deriva da Carta Administrativa Oficial de Portugal, Direção-Geral do Território, CAOP 2025, camada de freguesias do continente, transformada para WGS 84 e comprimida para distribuição.
