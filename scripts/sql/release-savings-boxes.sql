/*
    Prepara o banco para desfazer a migration AddSavingsBoxes quando já existem caixinhas.

    O Down da migration se recusa a rodar enquanto houver caixinhas. Este script é o tratamento explícito dos dados:

    - Cada caixinha vira uma fonte comum do tipo Other, com o mesmo nome, saldo, situação e histórico. Nenhum lançamento é
      apagado nem alterado: os depósitos, retiradas e transferências continuam sendo transferências entre fontes.
    - São apagados só os dados que a versão anterior não sabe guardar: finalidade, meta, prazo, vínculo, histórico de
      encerramentos e a configuração dos depósitos recorrentes. Os depósitos já previstos continuam como previstos.

    Faça backup antes, pare a API e rode conectado como pfm_migrator, no banco do PFM (o -I é obrigatório, por causa dos
    índices filtrados):

        sqlcmd -S 127.0.0.1,1433 -U pfm_migrator -C -I -b -d PFM -i scripts/sql/release-savings-boxes.sql

    Depois:

        dotnet ef database update AddInstallmentPlansAndBudgets --project src/PFM.Infrastructure --startup-project src/PFM.API
*/
SET NOCOUNT ON;
SET XACT_ABORT ON; -- qualquer erro desfaz tudo

BEGIN TRANSACTION;

DELETE o
FROM RecurrenceOccurrences AS o
JOIN Recurrences AS r ON r.Id = o.RecurrenceId
WHERE r.SavingsBoxId IS NOT NULL;

DELETE FROM Recurrences WHERE SavingsBoxId IS NOT NULL;
DELETE FROM SavingsBoxClosures;
DELETE FROM SavingsBoxes;

UPDATE FinancialSources SET Type = N'Other' WHERE Type = N'SavingsBox';

COMMIT TRANSACTION;
