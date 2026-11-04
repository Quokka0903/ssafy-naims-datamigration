namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>현장 DBA 에게 건넬 SQL 스크립트(권한 · 키 백업 · 복원).</summary>
public sealed partial class CryptoContext
{
    // ─────────────────────────────────────────────────────────────
    //  5) 원본 서버에서 실행할 백업/복원 스크립트
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 이관 계정에 복호화 권한을 부여하는 스크립트. sysadmin 으로 실행한다.
    ///
    /// 2026-07-22 실측: 키·인증서·FN_Decryption 은 원본 DB에 모두 살아 있었고
    /// (key_guid = ExpectedKeyGuid, 복호화 검증 성공), db_datareader 만 가진
    /// NaimsMig 이 메타데이터 가시성 때문에 0건으로 보고 있었을 뿐이다.
    /// 대칭키를 열려면 키에 VIEW DEFINITION, 이를 보호하는 인증서에 CONTROL 이 필요하다.
    /// 마스터키는 서비스 마스터키로 자동 개방되므로 추가 조치가 없다.
    /// </summary>
    public static string GrantScript(string login = "NaimsMig") => $@"
USE NAIMS;
GRANT VIEW DEFINITION ON SYMMETRIC KEY::{SymmetricKeyName} TO {login};
GRANT VIEW DEFINITION ON CERTIFICATE::{CertificateName}    TO {login};
GRANT CONTROL        ON CERTIFICATE::{CertificateName}     TO {login};
GRANT EXECUTE ON [dbo].[FN_Decryption]      TO {login};
GRANT EXECUTE ON [dbo].[Open_Symmetric_Key] TO {login};
".TrimStart();

    /// <summary>
    /// 키가 정말로 없는 환경(사본 DB 등)에서만 필요한 인증서 백업 스크립트.
    /// 통상적으로는 GrantScript() 로 해결된다.
    /// </summary>
    public static string BackupScript(string password = "Mig!2026Temp") => $@"
USE NAIMS;
-- ① 키가 살아 있는지 확인 (key_guid 가 {ExpectedKeyGuid} 여야 함)
SELECT name, key_guid, algorithm_desc FROM sys.symmetric_keys;
SELECT name, subject, expiry_date FROM sys.certificates;

-- ② 실제로 풀리는지 검증
OPEN SYMMETRIC KEY {SymmetricKeyName} DECRYPTION BY CERTIFICATE {CertificateName};
SELECT TOP 10 CLASS_ID, CONVERT(varchar(200), DECRYPTBYKEY(CLASS_NAME)) AS CLASS_NAME FROM CLASSES;
CLOSE SYMMETRIC KEY {SymmetricKeyName};

-- ③ ②가 성공했을 때만 백업
BACKUP CERTIFICATE {CertificateName}
  TO FILE = 'C:\temp\{CertificateName}.cer'
  WITH PRIVATE KEY (
      FILE = 'C:\temp\{CertificateName}.pvk',
      ENCRYPTION BY PASSWORD = '{password}'
  );
".TrimStart();

    /// <summary>백업 파일을 받은 뒤 작업용 DB에 복원하는 스크립트.</summary>
    public static string RestoreScript(string cerPath, string pvkPath, string password = "Mig!2026Temp") => $@"
USE NAIMS;
IF NOT EXISTS (SELECT 1 FROM sys.symmetric_keys WHERE name = '##MS_DatabaseMasterKey##')
    CREATE MASTER KEY ENCRYPTION BY PASSWORD = '{password}';

CREATE CERTIFICATE {CertificateName}
  FROM FILE = '{cerPath}'
  WITH PRIVATE KEY (FILE = '{pvkPath}', DECRYPTION BY PASSWORD = '{password}');

-- 주의: 대칭키는 원본과 동일한 KEY_SOURCE / IDENTITY_VALUE 로 만들어야
--       key_guid 가 같아지고 기존 암호문이 풀린다.
--       (원본 CREATE SYMMETRIC KEY 문 확보 필요)
-- CREATE SYMMETRIC KEY {SymmetricKeyName}
--   WITH ALGORITHM = AES_256,
--        KEY_SOURCE = '<원본과 동일>',
--        IDENTITY_VALUE = '<원본과 동일>'
--   ENCRYPTION BY CERTIFICATE {CertificateName};
".TrimStart();
}
