/*
    Logins do PFM com permissões mínimas, no lugar do sa.

    - pfm_app:      usado pela API em execução. Só lê e grava dados (db_datareader + db_datawriter).
    - pfm_migrator: usado SÓ para aplicar migrations (db_owner no banco do PFM). Não vai para a API.

    Nenhuma senha fica neste arquivo. O sqlcmd lê as variáveis abaixo do ambiente, e assim as senhas não aparecem na lista de
    processos nem no histórico do terminal. Rode conectado como administrador (ex.: sa), com o banco já criado:

        read -rs AppPassword;      export AppPassword         # PowerShell: $env:AppPassword = Read-Host -MaskInput
        read -rs MigratorPassword; export MigratorPassword
        export DatabaseName=PFM
        sqlcmd -S 127.0.0.1,1433 -U sa -C -b -i scripts/sql/create-app-logins.sql

    (o sqlcmd pede a senha do sa.) Depois, limpe as variáveis: unset AppPassword MigratorPassword.
    As senhas NÃO podem conter aspas simples ('): elas entram dentro de N'...' no CREATE LOGIN.
    O script pode ser rodado de novo: o que já existe é mantido (as senhas não são trocadas).
*/
:on error exit
SET NOCOUNT ON;

IF N'$(AppPassword)' = N'' OR N'$(MigratorPassword)' = N''
    THROW 50000, N'Defina as variáveis de ambiente AppPassword e MigratorPassword.', 1;

USE [master];

IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'pfm_app')
    CREATE LOGIN [pfm_app] WITH PASSWORD = N'$(AppPassword)', DEFAULT_DATABASE = [$(DatabaseName)],
        CHECK_POLICY = ON, CHECK_EXPIRATION = OFF;

IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'pfm_migrator')
    CREATE LOGIN [pfm_migrator] WITH PASSWORD = N'$(MigratorPassword)', DEFAULT_DATABASE = [$(DatabaseName)],
        CHECK_POLICY = ON, CHECK_EXPIRATION = OFF;

USE [$(DatabaseName)];

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'pfm_app')
    CREATE USER [pfm_app] FOR LOGIN [pfm_app];

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'pfm_migrator')
    CREATE USER [pfm_migrator] FOR LOGIN [pfm_migrator];

ALTER ROLE [db_datareader] ADD MEMBER [pfm_app];
ALTER ROLE [db_datawriter] ADD MEMBER [pfm_app];
ALTER ROLE [db_owner] ADD MEMBER [pfm_migrator];

PRINT N'Logins pfm_app e pfm_migrator prontos.';
