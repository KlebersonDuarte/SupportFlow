# SupportFlow

API local para chamados internos de TI. O solicitante abre e acompanha chamados. A equipe consulta a fila, distribui o atendimento e ajusta a classificação. Cada mudança fica registrada no histórico do protocolo.

## Iniciar no Windows

Use PowerShell, SDK .NET 10 e Docker Desktop com contêineres Linux. O Compose usa a edição Developer do SQL Server 2022 para desenvolvimento local. A inicialização define `ACCEPT_EULA=Y`. Reserve as portas locais 14339 e 7243.

Na pasta do repositório, execute

```powershell
dotnet restore
dotnet build
.\Start-Local.ps1
```

Abra o [Swagger local](https://localhost:7243/swagger/index.html). Se o navegador alertar sobre o certificado, verifique a confiança com `dotnet dev-certs https --check --trust`. Para confiar no certificado de desenvolvimento deste computador, use `dotnet dev-certs https --trust` e confirme a solicitação do Windows se desejar.

O script gera o arquivo local `.env` somente se ele ainda não existir. A chave JWT, a senha do banco e a senha das contas de demonstração ficam nesse arquivo ignorado pelo Git. Mantenha-o privado e preserve-o enquanto usar o volume. Alterar o arquivo depois da primeira carga não troca senhas já gravadas no SQL Server.

A API executa localmente com o perfil Development. O SQL Server escuta em `127.0.0.1:14339` e tem volume persistente. Quando o banco fica saudável, a API aplica as migrations e prepara os dados de demonstração. O ambiente usa uma conta administrativa do SQL Server e senhas compartilhadas de demonstração. Use-o apenas em desenvolvimento local.

Para parar, pressione Ctrl+C no terminal da API e execute `docker compose stop sql`. Para iniciar novamente com os mesmos dados, repita `.\Start-Local.ps1`. A opção `-DatabaseOnly` inicia apenas o banco. A opção `-NoBuild` reutiliza a compilação existente.

## Validar pelo Swagger

Todas as rotas ficam sob `/api/v1`. Os cinco logins de demonstração usam o valor de `Seed__Password` do arquivo local `.env`. Copie o valor completo depois do primeiro sinal de igual, incluindo um eventual sinal de igual no fim.

| Conta | Perfil | Acesso nesta entrega |
| --- | --- | --- |
| ana@example.com | Solicitante | Abrir e consultar os próprios chamados |
| bruno@example.com | Solicitante | Testar isolamento entre usuários |
| carlos@example.com | Técnico | Assumir, classificar e devolver chamados sob sua responsabilidade |
| lia@example.com | Técnica | Receber transferências e testar as mesmas ações de Carlos |
| marina@example.com | Administradora | Atribuir e transferir chamados |

1. Em `POST /auth/login`, use o e-mail de Ana e a senha local. Copie apenas o valor de `accessToken`. Em **Authorize**, cole o token sem o prefixo Bearer. O JWT dura 15 minutos.
2. Execute `GET /auth/me` e confira a identidade. Execute `GET /categories` e escolha um ID ativo.
3. Em `POST /tickets`, envie o exemplo abaixo substituindo o ID pelo valor escolhido. Espere 201 com o endereço em Location, protocolo, estado Open, prioridade Normal e responsável nulo.
4. Em `GET /tickets/{protocol}`, informe o protocolo exatamente como recebido. Em `GET /tickets/{protocol}/history`, espere o evento Created na sequência 1. O padrão é page=1 e pageSize=20, com até 100 itens por página.
5. Troque o token pelo de Bruno. As duas consultas ao protocolo de Ana devem retornar 404. Com Carlos ou Marina, as leituras devem funcionar e a abertura deve retornar 403.
6. Reinicie o ambiente sem apagar o volume e consulte o mesmo protocolo com Ana.

```json
{
  "title": "Rede indisponível",
  "description": "O computador da recepção está sem conexão.",
  "categoryId": 3
}
```

Título e descrição aceitam até 150 e 4.000 caracteres. Campos inválidos retornam 400. Categoria inexistente ou desativada retorna 422. O servidor identifica a autoria, define o protocolo e grava o histórico de abertura na mesma transação. Os erros usam Problem Details em português.

### Consultar a fila

Use `GET /tickets`. O solicitante vê apenas seus chamados. Para técnicos e administradores, a consulta padrão traz `Open` e `InProgress`. A fila mostra primeiro a prioridade `High`, depois `Normal`. Em cada grupo, os mais antigos aparecem primeiro, com desempate pelo protocolo.

Combine `status`, `priority`, `categoryId`, `assigneeId`, `requesterId` e `search` (parte do título ou protocolo completo). A paginação começa em `page=1` e usa `pageSize=20` por padrão, até 100. O total considera apenas os chamados visíveis com os filtros escolhidos.

### Distribuir um chamado pelo Swagger

Entre com Carlos e Lia separadamente e anote o `id` de cada um em `GET /auth/me`. Para mudar de conta, substitua o token em **Authorize**. Escolha um chamado aberto de Ana e copie a `rowVersion` da fila ou do detalhe. Em cada ação abaixo, envie essa versão em Base64 no JSON e guarde a nova versão devolvida em cada resposta 200.

Use o prefixo `/tickets/{protocol}` antes de cada rota da tabela. Substitua `{protocol}` pelo protocolo escolhido.

| Conta | Operação | Campos além de `rowVersion` | Resultado |
| --- | --- | --- | --- |
| Carlos | `POST /claim` | Nenhum | `InProgress` com Carlos |
| Carlos | `PATCH /category` | `categoryId` de outra categoria ativa | Categoria atualizada |
| Carlos | `PATCH /priority` | `priority` igual a `High` e `reason` | Prioridade alta |
| Marina | `POST /transfer` | `assigneeId` de Lia e `reason` | `InProgress` com Lia |
| Carlos | `POST /return-to-queue` | `reason` | 403, sem mudança de versão |
| Lia | `POST /return-to-queue` | `reason` | `Open` sem responsável |
| Marina | `POST /assign` | `assigneeId` de Carlos | `InProgress` com Carlos |

Em `GET /tickets/{protocol}/history`, confira sete eventos contando a abertura. A tentativa recusada de Carlos não cria evento. Uma versão antiga retorna 409. Consulte o chamado novamente e reveja a mudança antes de reenviar. Repetir a categoria ou prioridade atual também retorna 409. Um motivo obrigatório em branco ou com mais de 1.000 caracteres retorna 400. Destino ou categoria inválidos retornam 422.

O botão de saída do Swagger limpa o token do navegador. Logout global, anexos e resolução ficam para entregas posteriores.

## Testar e manter

```powershell
dotnet build
dotnet test --no-build
```

A suíte de integração cria um SQL Server descartável via Testcontainers. Ela usa dados próprios e não depende do volume de demonstração. Na primeira execução, o Docker baixa as imagens necessárias. Para trabalhar com migrations, restaure a ferramenta local com `dotnet tool restore`.

| Projeto | Responsabilidade |
| --- | --- |
| SupportFlow.Api | Controllers, JWT, erros, Swagger e inicialização local |
| SupportFlow.Core | Abertura, protocolo, fila, distribuição, classificação e contrato de persistência |
| SupportFlow.Infrastructure | EF Core, migrations, gravação transacional e leituras autorizadas |
| SupportFlow.UnitTests | Domínio e protocolo |
| SupportFlow.IntegrationTests | Contratos HTTP, autenticação e SQL Server real |
