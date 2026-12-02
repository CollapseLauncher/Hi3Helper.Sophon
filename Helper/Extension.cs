// ReSharper disable IdentifierTypo

using Google.Protobuf;
using Hi3Helper.Sophon.Infos;
using Hi3Helper.Sophon.Structs;
using SharpHPatchZ;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

#if NET11_0_OR_GREATER
using System.IO.Compression;
using ZstdStream = System.IO.Compression.ZstandardStream;
#else
using ZstdStream = ZstdNet.DecompressionStream;
#endif

namespace Hi3Helper.Sophon.Helper
{
    internal static class Extension
    {
#if !NET9_0_OR_GREATER
        private static readonly byte[] LookupFromHexTable =
        [
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 0,   1,
            2,   3,   4,   5,   6,   7,   8,   9,   255, 255,
            255, 255, 255, 255, 255, 10,  11,  12,  13,  14,
            15,  255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 10,  11,  12,
            13,  14,  15
        ];

        private static readonly byte[] LookupFromHexTable16 =
        [
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 0,   16,
            32,  48,  64,  80,  96,  112, 128, 144, 255, 255,
            255, 255, 255, 255, 255, 160, 176, 192, 208, 224,
            240, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 160, 176, 192,
            208, 224, 240
        ];

        internal static unsafe byte[] HexToBytes(ReadOnlySpan<char> source)
        {
            if (source.IsEmpty) return [];
            if (source.Length % 2 == 1)
                throw new IndexOutOfRangeException($"The length of the {nameof(source)} must be even!");

            int index = 0;
            int len = source.Length >> 1;

            fixed (char* sourceRef = &source[0])
            {
                if (*(int*)sourceRef == 7864368)
                {
                    if (source.Length == 2)
                    {
                        throw new InvalidOperationException();
                    }

                    index += 2;
                    len -= 1;
                }

                // ReSharper disable once TooWideLocalVariableScope
                byte add;
                byte[] result = new byte[len];

                fixed (byte* hiRef = &LookupFromHexTable16[0])
                {
                    fixed (byte* lowRef = &LookupFromHexTable[0])
                    {
                        fixed (byte* resultRef = &result[0])
                        {
                            char* s = &sourceRef[index];
                            byte* r = &resultRef[0];

                            while (*s != 0)
                            {
                                if (*s > 102 || (*r = hiRef[*s++]) == 255 || *s > 102 || (add = lowRef[*s++]) == 255)
                                {
                                    throw new InvalidOperationException();
                                }
                                *r++ += add;
                            }
                            return result;
                        }
                    }
                }
            }
        }
#else
        internal static byte[] HexToBytes(ReadOnlySpan<char> source)
            => Convert.FromHexString(source);
#endif

#nullable enable
        internal static ConfiguredTaskAwaitable<bool>
            CheckChunkXxh64HashAsync(this SophonChunk  chunk,
                                     Stream            outStream,
                                     byte[]            chunkXxh64Hash,
                                     bool              isSingularStream,
                                     CancellationToken token)
        {
            return Task.Factory.StartNew(Impl, token).ConfigureAwait(false);

            bool Impl()
            {
                XxHash64 hash        = new();
                Stream   streamToUse = isSingularStream ? outStream : GetChunkStream();

                long streamLen  = streamToUse.TryGetStreamLength();
                int  bufferSize = streamLen.GetFileStreamBufferSize();

#if NET6_0_OR_GREATER
                byte[]?           buffer     = bufferSize <= 4 << 10 ? null : ArrayPool<byte>.Shared.Rent(bufferSize);
                scoped Span<byte> bufferSpan = buffer ?? stackalloc byte[bufferSize];
#else
                byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
#endif

                try
                {
                    int read;
                    token.ThrowIfCancellationRequested();

#if NET6_0_OR_GREATER
                    while ((read = streamToUse.Read(bufferSpan)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hash.Append(bufferSpan[..read]);
                    }
#else
                    while ((read = streamToUse.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hash.Append(buffer.AsSpan(0, read));
                    }
#endif

                    bool isHashMatch = hash.GetHashAndReset()
                                           .AsSpan()
                                           .SequenceEqual(chunkXxh64Hash);

                    return isHashMatch;
                }
                finally
                {
                    if (buffer != null)
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
            }

            Stream GetChunkStream()
            {
                long chunkPosStart = chunk.ChunkOffset;
                long chunkPosEnd   = chunkPosStart + chunk.ChunkSizeDecompressed;
                return new ChunkStream(outStream, chunkPosStart, chunkPosEnd);
            }
        }

        internal static ConfiguredTaskAwaitable<bool>
            CheckChunkMd5HashAsync(this SophonChunk  chunk,
                                   Stream            outStream,
                                   bool              isSingularStream,
                                   CancellationToken token)
        {
            return Task.Factory.StartNew(Impl, token).ConfigureAwait(false);

            bool Impl()
            {
                using MD5 hash        = MD5.Create();
                Stream    streamToUse = isSingularStream ? outStream : GetChunkStream();

                long streamLen  = streamToUse.TryGetStreamLength();
                int  bufferSize = streamLen.GetFileStreamBufferSize() * 2;

                byte[]     buffer     = ArrayPool<byte>.Shared.Rent(bufferSize);

                try
                {
                    int read;
                    token.ThrowIfCancellationRequested();

                    while ((read = streamToUse.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hash.TransformBlock(buffer, 0, read, buffer, 0);
                    }

                    hash.TransformFinalBlock(buffer, 0, read);
#if NET6_0_OR_GREATER
                    byte[] resultHash = hash.Hash!;
#else
                    byte[] resultHash = hash.Hash;
#endif

                    bool isHashMatch = resultHash
                                      .AsSpan()
                                      .SequenceEqual(chunk.ChunkHashDecompressed);

                    return isHashMatch;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            Stream GetChunkStream()
            {
                long chunkPosStart = chunk.ChunkOffset;
                long chunkPosEnd   = chunkPosStart + chunk.ChunkSizeDecompressed;
                return new ChunkStream(outStream, chunkPosStart, chunkPosEnd);
            }
        }

        internal static long TryGetStreamLength(this Stream stream)
        {
            try
            {
                return stream.Length;
            }
            catch
            {
                return 0;
            }
        }
#nullable restore

        internal static string GetChunkStagingFilename(this SophonChunk chunk)
        {
            // An empty name would resolve the staged path to the chunk directory itself.
            if (string.IsNullOrEmpty(chunk.ChunkName))
            {
                throw new InvalidOperationException("Chunk name cannot be empty!");
            }

            return chunk.ChunkName;
        }

        /// <summary>
        ///     Remove chunks sharing the same <see cref="SophonChunk.ChunkName" />.
        /// </summary>
        internal static SophonChunk[] DistinctByChunkName(this SophonChunk[] chunks)
        {
            if (chunks.Length < 2)
            {
                return chunks;
            }

            HashSet<string>   seen   = new(StringComparer.Ordinal);
            List<SophonChunk> result = new(chunks.Length);
            foreach (SophonChunk chunk in chunks)
            {
                if (seen.Add(chunk.GetChunkStagingFilename()))
                {
                    result.Add(chunk);
                }
            }

            return result.Count == chunks.Length ? chunks : result.ToArray();
        }

        // Entries are not removed, as that would need a per-path reference count to stay race free.
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> StagingFileLocks =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        ///     Acquire an exclusive lock for a staged chunk path.
        /// </summary>
        /// <returns>A handle which releases the lock on disposal.</returns>
        internal static async Task<IDisposable> LockStagingFileAsync(this string path,
                                                                     CancellationToken token)
        {
            SemaphoreSlim semaphore = StagingFileLocks.GetOrAdd(path, static _ => new SemaphoreSlim(1, 1));
            await semaphore.WaitAsync(token).ConfigureAwait(false);
            return new StagingFileLock(semaphore);
        }

        private sealed class StagingFileLock : IDisposable
        {
            private readonly SemaphoreSlim _semaphore;

            public StagingFileLock(SemaphoreSlim semaphore) => _semaphore = semaphore;

            public void Dispose() => _semaphore.Release();
        }

        internal static bool TryGetChunkXxh64Hash(
            this string fileName,
            out  byte[] outHash)
        {
#if NET8_0_OR_GREATER
            return TryGetChunkXxh64Hash(fileName.AsSpan(), out outHash);
#else
            outHash = null;
            string[] splits = fileName.Split('_');
            if (splits.Length != 2)
                return false;

            if (splits[0].Length != 16)
                return false;

            outHash = HexToBytes(splits[0].AsSpan());
            return true;
#endif
        }

#if NET8_0_OR_GREATER
        internal static bool TryGetChunkXxh64Hash(
            ReadOnlySpan<char> fileName,
            out byte[]         outHash)
        {
            outHash = null;
            Span<Range> ranges = stackalloc Range[2];
            if (fileName.Split(ranges, '_') != 2)
            {
                return false;
            }

            ReadOnlySpan<char> nameSpan       = fileName;
            ReadOnlySpan<char> chunkXxh64Hash = nameSpan[ranges[0]];

            if (chunkXxh64Hash.Length != 16)
            {
                return false;
            }

            outHash = HexToBytes(chunkXxh64Hash);
            return true;
        }
#else
        // This is intentional as we don't have an alternative (for now).
        internal static bool TryGetChunkXxh64Hash(
            ReadOnlySpan<char> fileName,
            out byte[]         outHash)
            => fileName.ToString().TryGetChunkXxh64Hash(out outHash);
#endif

        internal static void EnsureOrThrowOutputDirectoryExistence(this SophonAsset asset,
                                                                   string           outputDirPath)
        {
            if (string.IsNullOrEmpty(outputDirPath))
            {
                throw new ArgumentNullException(nameof(asset), "Directory path cannot be empty or null!");
            }

            if (!Directory.Exists(outputDirPath))
            {
                throw new DirectoryNotFoundException($"Directory path: {outputDirPath} does not exist!");
            }
        }

        internal static void EnsureOrThrowChunksState(this SophonAsset asset)
        {
            if (asset.Chunks == null || asset.Chunks.Length == 0)
            {
                throw new NullReferenceException("This asset does not have chunk(s)!");
            }
        }

        internal static void EnsureOrThrowStreamState(this SophonAsset asset,
                                                      Stream           outStream)
        {
            if (outStream == null)
            {
                throw new NullReferenceException("Output stream cannot be null!");
            }

            if (!outStream.CanSeek)
            {
                throw new NotSupportedException("Output stream must be seekable!");
            }
        }

        internal static FileInfo CreateFileInfo(this string filePath)
        {
            FileInfo fileInfo = new(filePath);
            if (fileInfo.Directory is { Exists: false } directoryInfo)
            {
                directoryInfo.Create();
            }

            if (fileInfo.Exists)
            {
                fileInfo.IsReadOnly = false;
            }

            return fileInfo;
        }

        internal static async Task<HttpResponseMessage>
            GetChunkAndIfAltAsync(this HttpClient   httpClient,
                                  string            chunkName,
                                  SophonChunksInfo  currentSophonChunkInfo,
                                  SophonChunksInfo  altSophonChunkInfo,
                                  CancellationToken token = default)
        {
            // Concat the string
            string url = currentSophonChunkInfo.ChunksBaseUrl?.TrimEnd('/') + '/' + chunkName;

            bool isDispose = false;
            HttpResponseMessage httpResponseMessage = null;
            try
            {
                // Try to get the HttpResponseMessage
                httpResponseMessage = await httpClient.GetAsync(
                    url,
                    HttpCompletionOption.ResponseHeadersRead,
                    token);

                // If it fails and does have the alt SophonChunksInfo, then try to return
                // with the alt one
                if (httpResponseMessage.IsSuccessStatusCode || altSophonChunkInfo == null)
                {
                    return httpResponseMessage;
                }

                // Dispose the previous HttpResponseMessage
                isDispose = true;

                // Return another one from alt
                return await httpClient.GetChunkAndIfAltAsync(chunkName,
                                                              altSophonChunkInfo,
                                                              null,
                                                              token);

                // If it doesn't fail or has no alt even though it's failing or not, then return
            }
            finally
            {
                // If the old one is asked to be disposed, then do it.
                if (isDispose)
                    httpResponseMessage.Dispose();
            }
        }

        internal static (T Data, bool IsSuccess) TryReadFromCached<T>(
            SophonManifestInfo manifestInfo,
            out string         localMetadataPath,
            MessageParser<T>   messageParser)
            where T : IMessage<T>
        {
            const string metadataMarkName = "manifest_";
            localMetadataPath = string.Empty;

#pragma warning disable CA1510
            if (manifestInfo == null)
#pragma warning restore CA1510
            {
                throw new ArgumentNullException(nameof(manifestInfo));
            }

            string currentUserDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localLowDir = Path.Combine(currentUserDir, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ?
                                                  @"AppData\LocalLow\CollapseLauncher\_sophonMetadataCache" :
                                                  $"sophon{Path.PathSeparator}metadatacache");

            Directory.CreateDirectory(localLowDir);

            string metadataFilename = Path.GetFileName(manifestInfo.ManifestFileUrl ?? "");
            string cachedFilepath   = Path.Combine(localLowDir, metadataFilename);
            localMetadataPath = cachedFilepath;

            if (!File.Exists(cachedFilepath) ||
                !metadataFilename.StartsWith(metadataMarkName, StringComparison.OrdinalIgnoreCase))
            {
                return (default, false);
            }

            ReadOnlySpan<char> metadataOnlyHashName = metadataFilename.AsSpan(metadataMarkName.Length);
            if (!TryGetChunkXxh64Hash(metadataOnlyHashName, out byte[] metadataXxh64Hash))
            {
                return (default, false);
            }

            using FileStream stream = File.Open(cachedFilepath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length == 0)
            {
                return (default, false);
            }

            byte[]     readBytes  = ArrayPool<byte>.Shared.Rent((int)manifestInfo.ManifestSize);
            Span<byte> bufferHash = stackalloc byte[8];
            try
            {
                int offset = 0;
                int read;
#if NET6_0_OR_GREATER
                while ((read = stream.Read(readBytes.AsSpan(offset))) > 0)
                {
                    offset += read;
                }
#else
                while ((read = stream.Read(readBytes, offset, readBytes.Length - offset)) > 0)
                {
                    offset += read;
                }
#endif

                XxHash64.TryHash(readBytes.AsSpan(0, offset), bufferHash, out _);
                // ReSharper disable once ConvertIfStatementToReturnStatement
                if (!bufferHash.SequenceEqual(metadataXxh64Hash))
                {
                    return (default, false);
                }

                using Stream parserStream = manifestInfo.IsUseCompression ?
                    GetDecompressorStream(stream) :
                    stream;

                return (messageParser.ParseFrom(parserStream), true);
            }
            // ReSharper disable once RedundantCatchClause
            catch
            {
#if DEBUG
                throw;
#else
                return (default, false);
#endif
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBytes);
            }

            static ZstdStream GetDecompressorStream(Stream sourceStream)
            {
                sourceStream.Position = 0;
#if NET11_0_OR_GREATER
                return new ZstdStream(sourceStream, CompressionMode.Decompress);
#else
                return new ZstdStream(sourceStream);
#endif
            }
        }

#if NETSTANDARD2_0_OR_GREATER
        internal static HashSet<T> ToHashSet<T>(this IEnumerable<T> enumerable, IEqualityComparer<T> comparer) => new(enumerable, comparer);
        internal static HashSet<T> ToHashSet<T>(this IEnumerable<T> enumerable) => [.. enumerable];
#endif

        internal static async Task<T> ReadProtoFromManifestInfo<T>(this HttpClient    httpClient,
                                                                   SophonManifestInfo manifestInfo,
                                                                   MessageParser<T>   messageParser,
                                                                   CancellationToken  innerToken)
            where T : IMessage<T>
        {
            (T cachedData, bool isSuccess) = TryReadFromCached(manifestInfo,
                                                               out string localMetadataPath,
                                                               messageParser);
            if (isSuccess)
            {
                return cachedData;
            }

            FileInfo localMetadataInfo = new(localMetadataPath);
            if (localMetadataInfo.Exists)
            {
                localMetadataInfo.IsReadOnly = false;
            }

            using HttpResponseMessage httpResponseMessage = await httpClient
                .GetAsync(manifestInfo.ManifestFileUrl,
                          HttpCompletionOption.ResponseHeadersRead,
                          innerToken
                         );
#if NET6_0_OR_GREATER
            await
#endif
            using Stream manifestProtoStream = await httpResponseMessage
                                                     .EnsureSuccessStatusCode()
                                                     .Content
                                                     .ReadAsStreamAsync(
#if NET6_0_OR_GREATER
                                                                        innerToken
#endif
                                                                       );
#if NET6_0_OR_GREATER
            await
#endif
            using FileStream manifestLocalStream = localMetadataInfo.Create();

#if NET6_0_OR_GREATER
            await manifestProtoStream.CopyToAsync(manifestLocalStream, innerToken);
#else
            await manifestProtoStream.CopyToAsync(manifestLocalStream, 64 << 10, innerToken);
#endif

            manifestLocalStream.Position = 0;

#if NET6_0_OR_GREATER
            await
#endif
            using Stream decompressedProtoStream = manifestInfo.IsUseCompression ?
                GetDecompressorStream(manifestLocalStream) :
                manifestLocalStream;
            return await Task<T>.Factory.StartNew(() => messageParser.ParseFrom(decompressedProtoStream),
                                                  innerToken,
                                                  TaskCreationOptions.DenyChildAttach,
                                                  TaskScheduler.Default);

            static ZstdStream GetDecompressorStream(Stream sourceStream)
            {
#if NET11_0_OR_GREATER
                return new ZstdStream(sourceStream, CompressionMode.Decompress);
#else
                return new ZstdStream(sourceStream);
#endif
            }
        }

        internal static FileInfo GetLegacyOrHoyoPlayPatchChunkPath(this SophonPatchAsset asset, string patchOutputDir)
        {
#if NET8_0_OR_GREATER
            ArgumentNullException.ThrowIfNull(asset);

            ArgumentException.ThrowIfNullOrEmpty(patchOutputDir);
            ArgumentException.ThrowIfNullOrEmpty(asset.PatchNameSource, nameof(asset.PatchNameSource));
#else
            if (asset == null) throw new ArgumentNullException(nameof(asset));
            if (string.IsNullOrEmpty(patchOutputDir)) throw new ArgumentNullException(nameof(patchOutputDir));
            if (string.IsNullOrEmpty(asset.PatchNameSource)) throw new ArgumentNullException(nameof(asset.PatchNameSource));
#endif

            string nativeChunkPath = Path.Combine(patchOutputDir, asset.PatchNameSource);

#if NET6_0_OR_GREATER
            ReadOnlySpan<char> outputDirParent = Path.GetDirectoryName(patchOutputDir.AsSpan());

            // ReSharper disable once StringLiteralTypo
            string hoyoPlayChunkDir  = Path.Join(outputDirParent, "ldiff");
            string hoyoPlayChunkPath = Path.Combine(hoyoPlayChunkDir, asset.PatchNameSource);

            string legacyChunkDir  = Path.Join(outputDirParent, "chunk_collapse");
            string legacyChunkPath = Path.Combine(legacyChunkDir, asset.PatchNameSource);
#else
            string outputDirParent = Path.GetDirectoryName(patchOutputDir);

            // ReSharper disable once StringLiteralTypo
            string hoyoPlayChunkDir  = Path.Combine(outputDirParent ?? "", "ldiff");
            string hoyoPlayChunkPath = Path.Combine(hoyoPlayChunkDir, asset.PatchNameSource);

            string legacyChunkDir  = Path.Combine(outputDirParent ?? "", "chunk_collapse");
            string legacyChunkPath = Path.Combine(legacyChunkDir, asset.PatchNameSource);
#endif

            FileInfo hoyoPlayChunkInfo = hoyoPlayChunkPath.CreateFileInfo();
            FileInfo legacyChunkInfo   = legacyChunkPath.CreateFileInfo();
            FileInfo nativeChunkInfo   = nativeChunkPath.CreateFileInfo();

            // Check for HoYoPlay LDiff path first
            if (hoyoPlayChunkInfo.Exists && hoyoPlayChunkInfo.Length == asset.PatchSize)
            {
                return hoyoPlayChunkInfo;
            }

            // If none, check for legacy path
            if (legacyChunkInfo.Exists && legacyChunkInfo.Length == asset.PatchSize)
            {
                return legacyChunkInfo;
            }

            // Otherwise, use native path info
            return nativeChunkInfo;
        }

        internal static int GetFileStreamBufferSize(this long fileSize)
            => fileSize switch
               {
                   // 128 KiB
                   <= 128 << 10 => 4 << 10,
                   // 1 MiB
                   <= 1 << 20 => 64 << 10,
                   // 32 MiB
                   <= 32 << 20 => 128 << 10,
                   // 100 MiB
                   <= 100 << 20 => 512 << 10,
                   _ => 1 << 20
               };

        internal static PatchOptions GetPatchOptions(this FileInfo fileInfo)
            => fileInfo.Exists ? fileInfo.Length.GetPatchOptions() : PatchOptions.Default;

        internal static PatchOptions GetPatchOptions(this long fileSize)
            => fileSize switch
                {
                    <= 128 << 10 => PatchOptions.SmallBuffer,
                    <= 1 << 20   => PatchOptions.Default,
                    _            => PatchOptions.BigBuffer
                }
#if NET6_0_OR_GREATER
                with
                {
                    UseSIMD = true
                }
#endif
        ;
    }
}