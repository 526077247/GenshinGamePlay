using System;
using System.IO;
using YooAsset;
using UnityEngine;

namespace TaoTie
{
    /// <summary>
    /// 资源文件解密流
    /// </summary>
    public class BundleStream : FileStream
    {
        public BundleStream(string path, FileMode mode, FileAccess access, FileShare share) : base(path, mode, access, share)
        {
        }
        public BundleStream(string path, FileMode mode) : base(path, mode)
        {
        }

        public override int Read(byte[] array, int offset, int count)
        {
            var index = base.Read(array, offset, count);
            for (int i = offset; i < offset + index; i++)
            {
                array[i] ^= Define.KEY;
            }
            return index;
        }
    }
    /// <summary>
    /// 资源文件流加载解密类（YooAsset v3：IBundleStreamDecryptor）
    /// </summary>
    public class FileStreamDecryption : IBundleStreamDecryptor
    {
        public int GetBufferSize(BundleDecryptArgs args)
        {
            return 1024;
        }

        public Stream CreateDecryptionStream(BundleDecryptArgs args)
        {
            return new BundleStream(args.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
    }

    /// <summary>
    /// Web 平台内存解密类（YooAsset v3：IBundleMemoryDecryptor）
    /// </summary>
    public class WebDecryption : IBundleMemoryDecryptor
    {
        public byte[] GetDecryptedData(BundleDecryptArgs args)
        {
            var source = args.FileData;
            var copyData = new byte[source.Length];
            Buffer.BlockCopy(source, 0, copyData, 0, source.Length);
            for (int i = 0; i < copyData.Length; i++)
            {
                copyData[i] ^= Define.KEY;
            }
            return copyData;
        }
    }
}