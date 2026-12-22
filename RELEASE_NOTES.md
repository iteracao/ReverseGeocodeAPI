# ReverseGeocodeAPI Local 1.0.0

Primeira versão preparada para instalação manual em Windows x64 com IIS e Hosting Bundle .NET 10. Deriva da baseline Cloud `v1.0.9` no commit `1ab4c4d2ab2db8ab52e2d5776e2d2b94931e8191`. Identificador previsto para esta edição — `local-v1.0.0`.

## Funcionalidades

- Reverse geocoding com o contrato de oito campos, lista administrativa plana e geometria GeoJSON por DICOFRE.
- CAOP 2025 de Portugal continental com 3 049 freguesias. Os três contratos partilham a edição validada em memória, com data de referência de 31 de dezembro de 2025.
- Identidade técnica configurada externamente, Basic sobre HTTPS, redes autorizadas e limite de pedidos por origem. A instalação requer credenciais próprias.
- Sondas autenticadas de processo e prontidão, logs JSON com retenção e rotação e validação prévia de novas edições da CAOP.

## Instalação e validação

A distribuição contém o executável, bibliotecas, dados, configuração de exemplo, documentação e licenças. A validação inclui compilação Release, regressão, auditoria NuGet direta e transitiva, verificação do ZIP e execução do pacote extraído. O ficheiro SHA-256 acompanha a distribuição.

Na preparação desta versão, a compilação Release terminou sem erros nem avisos e passaram os 37 testes. A auditoria NuGet não identificou vulnerabilidades conhecidas ou pacotes descontinuados. O ensaio do executável extraído confirmou o acesso por HTTPS, a prontidão da CAOP, os três contratos e a ausência dos valores de teste nos logs.

Ver [contratos da API](README.md) e [instalação, aceitação e recuperação](DEPLOYMENT.md). A validação em IIS com a configuração definitiva deve ocorrer no ambiente de destino antes da entrada em serviço.
