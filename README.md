# SupportFlow

API local para chamados internos de TI. A equipe distribui os atendimentos e registra as soluções. O solicitante acompanha cada protocolo, confirma a solução ou reabre o chamado. O histórico preserva todas as tentativas.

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

### Executar a API em Linux pelo Docker

Como alternativa ao processo .NET no Windows, use PowerShell 7.2 ou superior, Git, Docker Desktop em modo Linux e os pacotes locais do projeto.

```powershell
dotnet restore
.\Start-Local.ps1 -Docker
```

O contêiner compila a API em Release a partir dos fontes e atende no mesmo [Swagger local](https://localhost:7243/swagger/index.html). A porta é publicada apenas em 127.0.0.1. Use um único modo por vez. O modo Docker usa o SQL e a pasta de anexos padrão da demonstração. O contêiner gera um certificado HTTPS de desenvolvimento próprio, que pode provocar um aviso de confiança no navegador. A opção `-NoBuild` se aplica somente à execução nativa. Ao terminar, pressione Ctrl+C para encerrar o contêiner da API e execute `docker compose stop sql` se quiser parar o banco.

## Validar pelo Swagger

Todas as rotas ficam sob `/api/v1`. Os cinco logins de demonstração usam o valor de `Seed__Password` do arquivo local `.env`. Copie o valor completo depois do primeiro sinal de igual, incluindo um eventual sinal de igual no fim.

| Conta | Perfil | Acesso nesta entrega |
| --- | --- | --- |
| ana@example.com | Solicitante | Abrir, consultar, cancelar, reabrir e confirmar a solução dos próprios chamados |
| bruno@example.com | Solicitante | Testar isolamento entre usuários |
| carlos@example.com | Técnico | Assumir, classificar, devolver e resolver chamados sob sua responsabilidade |
| lia@example.com | Técnica | Receber transferências e testar as mesmas ações de Carlos |
| marina@example.com | Administradora | Gerenciar contas e categorias, atribuir, transferir e encerrar chamados resolvidos de solicitantes inativos |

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

### Resolver, reabrir e confirmar

Continue com o chamado atribuído a Carlos. Use o mesmo prefixo `/tickets/{protocol}` e a última `rowVersion` em cada POST. Para recuperar a versão atual, consulte `GET /tickets/{protocol}`. O Swagger usa o token da última conta autorizada.

| Conta | Operação | Campos além de `rowVersion` | Resultado |
| --- | --- | --- | --- |
| Carlos | `POST /resolve` | `resolution` com “Cabo substituído” | `Resolved`, sem responsável |
| Ana | `POST /reopen` | `reason` com “A conexão voltou a cair” | `InProgress` com Carlos |
| Carlos | `POST /resolve` | `resolution` com “Porta do switch substituída” | `Resolved` |
| Ana | `GET /solutions?page=1&pageSize=20` | Sem corpo | As duas soluções em ordem de registro |
| Ana | `POST /confirm` | Nenhum | `Closed`, com `closedAt` preenchido no detalhe |

Exemplo de uma resolução. Substitua a versão pela recebida do servidor.

```json
{
  "resolution": "Cabo substituído",
  "rowVersion": "AAAAAAAAB9E="
}
```

A solução exige texto com conteúdo de até 4.000 caracteres. Cada tentativa tem o número de sequência, autor e data do respectivo evento. A consulta permite de 1 a 100 itens por página. Outro solicitante recebe 404. A reabertura considera apenas o autor da última solução. Se ele estiver inativo, o chamado volta a `Open` sem responsável.

### Cancelar ou encerrar administrativamente

- Com Ana, abra outro chamado e envie `POST /tickets/{protocol}/cancel` com `rowVersion` e `reason` antes da assunção. Confira `Cancelled` e `closedAt` nulo. Se Carlos tentar assumir com a versão atual, receberá 409.
- Com Marina, `POST /tickets/{protocol}/administrative-close` exige `rowVersion`, `reason`, estado `Resolved` e solicitante inativo. Com Ana ativa, a resposta é 409. A suíte de integração simula a desativação apenas no SQL Server descartável e verifica o encerramento com o autor e o motivo registrados.

Os motivos exigem conteúdo de até 1.000 caracteres. Não há fechamento automático. Os chamados em `Closed` e `Cancelled` continuam disponíveis para consulta. Use o filtro `status` para encontrá-los na fila da equipe.

### Conversar e enviar arquivos

Em `POST /tickets` e `POST /tickets/{protocol}/comments`, selecione o formato do corpo em **Try it out**. Para texto sem anexos, mantenha `application/json`. Para anexar, use `multipart/form-data` e repita o campo `files` para cada arquivo.

1. Com Ana, abra um chamado usando `title`, `description`, `categoryId` e um PDF. Confira o protocolo, a versão e os eventos `Created` e `AttachmentsAdded`.
2. Com Carlos, assuma o chamado. Guarde a versão devolvida, envie um comentário em `content` com um PNG e confira a resposta 201. O comentário não exige nem modifica a `rowVersion`. Ele registra `Commented` e, quando há anexos, um único `AttachmentsAdded` por lote.
3. Com Ana, consulte `GET /tickets/{protocol}/comments` e `GET /tickets/{protocol}/attachments`. Use `page` e `pageSize` para paginar. O PDF da abertura tem `commentId` nulo. O PNG aponta para o comentário de Carlos.
4. Em `GET /tickets/{protocol}/attachments/{id}`, informe o protocolo e o ID do arquivo para baixar. Com Bruno, o mesmo pedido deve retornar 404. Usar o ID em outro protocolo também retorna 404.
5. Reinicie a API preservando o volume SQL e a pasta privada. Repita o download com Ana e confira os arquivos.

Exemplo de comentário sem arquivos

```json
{ "content": "A rede voltou a funcionar no segundo andar." }
```

O texto é obrigatório e aceita até 4.000 caracteres. O solicitante comenta nos próprios chamados em `Open` ou `InProgress`. Somente o técnico responsável pode responder em `InProgress`. Administradores podem consultar a conversa. Em `Resolved`, `Closed` ou `Cancelled`, a conversa fica disponível para leitura pelo solicitante e pela equipe.

| Condição | Resultado |
| --- | --- |
| Até três PNG, JPEG ou PDF de até 5.000.000 bytes cada | Envio aceito se todos forem válidos |
| Texto inválido, formulário sem arquivos ou mais de três arquivos | 400 |
| Arquivo acima do limite | 413 |
| Formato de requisição incompatível | 415 |
| Arquivo vazio ou divergência entre extensão, tipo e estrutura do conteúdo | 422 |

O servidor confere assinaturas e elementos da estrutura dos formatos. Essa verificação não substitui uma análise antimalware. Se um arquivo falhar, a API recusa todo o envio.

### Persistência local dos anexos

A pasta privada `src/SupportFlow.Api/.supportflow-files/` fica fora do diretório público e é ignorada pelo Git. Para escolher outra pasta privada, configure `Attachments__Directory` com um caminho absoluto dedicado ao banco local. Mantenha os arquivos e o banco juntos nos backups. O SQL Server guarda os metadados, incluindo a chave interna e o SHA-256.

A API só permite download de registros confirmados. Durante um envio, cada arquivo tem um marcador `.pending`. Na inicialização, a API verifica os marcadores de envios interrompidos, mantém arquivos referenciados no banco, remove resíduos sem referência e ignora envios ainda em andamento.

### Administrar contas e categorias

Entre como Marina. Use `GET /admin/users` e `GET /admin/categories` para consultar todos os registros, inclusive os inativos. As páginas começam em 1 e trazem 20 itens por padrão, com limite de 100. As onze operações administrativas exigem o perfil `Admin`.

1. Em `POST /admin/categories`, envie `{"name":"Impressoras","description":"Impressão local"}`. Guarde o ID da resposta 201.
2. Em `POST /admin/users`, informe `fullName`, `email`, `password` e `role`. Use um e-mail de teste novo, uma senha exclusiva e o perfil `Technician`. Consulte `GET /admin/users/{id}` e confira o cadastro ativo. E-mail ou categoria em duplicidade retorna 409.
3. Faça login com o técnico e guarde o token. Com Ana, abra um chamado na categoria criada. Com Marina, use `POST /tickets/{protocol}/assign` com o ID do técnico e a `rowVersion` do chamado.
4. Tente `POST /admin/users/{id}/deactivate` para o técnico. Espere 409 com `TECHNICIAN_BUSY`. Transfira o chamado para Lia, informando o motivo e a versão atual. Agora a desativação deve retornar 204. O token antigo recebe 401 em `GET /auth/me`, inclusive depois de `POST /admin/users/{id}/activate`. A última conta administrativa ativa é protegida por 409 com `LAST_ACTIVE_ADMIN`.
5. Use `PATCH /admin/categories/{id}` para renomear a categoria. Omitir a descrição mantém o texto e enviar `{"description":null}` limpa o campo. Execute `POST /admin/categories/{id}/deactivate`. A categoria sai de `GET /categories`, novas seleções retornam 422 e o histórico preserva o nome original do evento. Use `POST /admin/categories/{id}/activate` para disponibilizá-la novamente.
6. Repita uma ativação ou desativação. O resultado continua 204 e a API preserva os dados e as sessões existentes.

`PATCH /admin/users/{id}` aceita somente `fullName` e `email`. Mudar o e-mail encerra as sessões dessa conta. Mudar apenas o nome mantém o acesso. Os perfis de criação são `Requester`, `Technician` e `Admin`. A primeira carga de usuários acontece apenas com a tabela vazia. Se alterar um e-mail de demonstração, use o novo endereço nos próximos logins, inclusive após reiniciar a API.

### Encerrar todas as sessões

Entre duas vezes na mesma conta e guarde os dois tokens. Use um deles em `POST /auth/logout` sem corpo e confira o retorno 204. Em `GET /auth/me`, ambos passam a receber 401. Outras contas continuam conectadas. O botão de saída do Swagger apenas limpa o token do navegador.

## Testar e manter

```powershell
dotnet build
dotnet test --no-build
```

A suíte de integração cria um SQL Server descartável via Testcontainers. Ela usa dados próprios e não depende do volume de demonstração. Na primeira execução, o Docker baixa as imagens necessárias. Para trabalhar com migrations, restaure a ferramenta local com `dotnet tool restore`.

### Testes em contêineres Linux

Para validar a partir dos fontes sem carregar DLLs do projeto no Windows, execute os comandos abaixo na pasta do repositório com PowerShell 7.2 ou superior e Docker Desktop em modo Linux.

```powershell
dotnet restore
.\Test-Docker.ps1
```

O script copia os fontes e os pacotes restaurados para uma pasta temporária. O SDK .NET 10 em Linux compila em Release e roda os mesmos testes contra um SQL Server 2022 descartável em uma rede interna, sem portas publicadas. A API de demonstração não precisa estar ligada. Os arquivos privados, o .env, os binários do Windows e o socket do Docker ficam fora dos contêineres. O script remove o ambiente de teste ao terminar.

Se mudar dependências, repita `dotnet restore` antes do teste. O primeiro uso pode exigir o download das imagens. O resultado em Linux verifica a aplicação nesse ambiente e não altera a política de execução de DLLs no Windows.

| Projeto | Responsabilidade |
| --- | --- |
| SupportFlow.Api | Controllers, JWT, erros, Swagger e inicialização local |
| SupportFlow.Core | Contas, categorias, protocolo, fila, distribuição, classificação, ciclo do chamado e contratos de persistência |
| SupportFlow.Infrastructure | EF Core, migrations, gravação transacional e leituras autorizadas |
| SupportFlow.UnitTests | Domínio e protocolo |
| SupportFlow.IntegrationTests | Contratos HTTP, autenticação e SQL Server real |
