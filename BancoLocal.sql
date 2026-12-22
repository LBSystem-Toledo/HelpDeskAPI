-- DB_Auth. Não altera a modalidade dos clientes existentes.
-- A sp_ObterCredenciais deve devolver TipoAcesso e ChaveDados para o banco ativo.
SET XACT_ABORT ON;
GO
IF COL_LENGTH('dbo.ConexoesClientes','TipoAcesso') IS NULL
    THROW 50200,N'Confira a coluna ConexoesClientes.TipoAcesso antes da implantação.',1;

-- Só amplia restrições simples que permitiam exclusivamente 1 e 2.
-- Preserva o nome e os demais domínios, inclusive instalações com tipo legado 0.
DECLARE @constraint sysname, @comando nvarchar(max);
SELECT @constraint = name FROM sys.check_constraints
WHERE parent_object_id = OBJECT_ID('dbo.ConexoesClientes')
  AND REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(UPPER(definition),' ',''),'[',''),']',''),'(',''),')','')
      IN ('TIPOACESSO=1ORTIPOACESSO=2','TIPOACESSO=2ORTIPOACESSO=1',
          'TIPOACESSOIN1,2','TIPOACESSOIN2,1','TIPOACESSOBETWEEN1AND2');
IF @constraint IS NOT NULL
BEGIN
    BEGIN TRANSACTION;
    SET @comando = N'ALTER TABLE dbo.ConexoesClientes DROP CONSTRAINT ' + QUOTENAME(@constraint)
        + N'; ALTER TABLE dbo.ConexoesClientes WITH CHECK ADD CONSTRAINT ' + QUOTENAME(@constraint)
        + N' CHECK (TipoAcesso IN (1,2,3));';
    EXEC sys.sp_executesql @comando;
    COMMIT;
END;
SELECT name, definition FROM sys.check_constraints
WHERE parent_object_id = OBJECT_ID('dbo.ConexoesClientes') AND definition LIKE '%TipoAcesso%';
GO
IF OBJECT_ID('dbo.LB_LicencaLocal','U') IS NULL
    CREATE TABLE dbo.LB_LicencaLocal (
        Banco nvarchar(128) NOT NULL PRIMARY KEY,
        Identificador binary(32) NOT NULL,
        AlteradaEm datetime2 NOT NULL,
        AlteradaPor sysname NOT NULL
    );
GO
-- Somente para o administrador do gateway. A emissão substitui o código anterior.
CREATE OR ALTER PROCEDURE dbo.LB_EmitirLicencaLocal
    @Banco nvarchar(128), @Renovar bit = 0
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    SET @Banco = NULLIF(LTRIM(RTRIM(@Banco)),N'');
    IF @Banco IS NULL THROW 50201,N'Informe o nome do banco.',1;
    DECLARE @codigo varbinary(32) = CRYPT_GEN_RANDOM(32);
    BEGIN TRANSACTION;
    IF EXISTS (SELECT 1 FROM dbo.LB_LicencaLocal WITH (UPDLOCK,HOLDLOCK) WHERE Banco=@Banco)
    BEGIN
        IF ISNULL(@Renovar,0) <> 1 THROW 50202,N'Já existe um código para o banco. Para substituir, informe @Renovar = 1.',1;
        UPDATE dbo.LB_LicencaLocal SET Identificador=HASHBYTES('SHA2_256',@codigo),
            AlteradaEm=SYSUTCDATETIME(), AlteradaPor=ORIGINAL_LOGIN() WHERE Banco=@Banco;
    END
    ELSE
        INSERT dbo.LB_LicencaLocal(Banco,Identificador,AlteradaEm,AlteradaPor)
        VALUES (@Banco,HASHBYTES('SHA2_256',@codigo),SYSUTCDATETIME(),ORIGINAL_LOGIN());
    COMMIT;
    SELECT CONVERT(char(64),@codigo,2) AS CodigoLicenca;
END;
GO
-- A conta da API precisa somente de EXECUTE nesta procedure e na sp_ObterCredenciais.
CREATE OR ALTER PROCEDURE dbo.LB_ValidarLicencaLocal
    @Banco nvarchar(128), @Identificador binary(32)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT CONVERT(bit,CASE WHEN EXISTS (SELECT 1 FROM dbo.LB_LicencaLocal
        WHERE Banco=@Banco AND Identificador=@Identificador) THEN 1 ELSE 0 END);
END;
GO
-- Exemplo de emissão após configurar TipoAcesso = 3 para o cliente:
-- EXEC dbo.LB_EmitirLicencaLocal @Banco=N'ERP_CLIENTE';
