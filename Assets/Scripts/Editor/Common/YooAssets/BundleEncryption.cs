using System;
using System.IO;
using YooAsset;

namespace TaoTie
{
    /// <summary>
    /// 文件流加密方式
    /// </summary>
    public class FileStreamEncryption : IBundleEncryptor
    {
        public BundleEncryptResult Encrypt(BundleEncryptArgs args)
        {
            var fileData = File.ReadAllBytes(args.FilePath);
            for (int i = 0; i < fileData.Length; i++)
            {
                fileData[i] ^= Define.KEY;
            }

            return new BundleEncryptResult(true, fileData);
        }
    }
}