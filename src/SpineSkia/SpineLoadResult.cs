using System;
using System.IO;
using System.Text.Json;

namespace SpineSkia
{
    public enum SpineLoadError
    {
        None,
        FileNotFound,
        MissingPage,
        UnsupportedVersion,
        InvalidAtlas,
        DecodeFailed,
        InvalidData,
        Unknown,
    }

    /// <summary>加载失败的诊断结果；供宿主显示错误而不是直接崩溃。</summary>
    public sealed class SpineLoadResult
    {
        public bool Success { get; }
        public bool IsSuccess => Success;
        public SpineAsset Asset { get; }
        public SpineLoadError Error { get; }
        public string Message { get; }
        public string ExceptionType { get; }
        public string SpineVersion { get; }

        private SpineLoadResult(bool success, SpineAsset asset, SpineLoadError error,
            string message, string exceptionType, string spineVersion)
        {
            Success = success;
            Asset = asset;
            Error = error;
            Message = message;
            ExceptionType = exceptionType;
            SpineVersion = spineVersion;
        }

        public static SpineLoadResult Ok(SpineAsset asset)
        {
            if (asset == null) throw new ArgumentNullException(nameof(asset));
            return new SpineLoadResult(true, asset, SpineLoadError.None, null, null, null);
        }

        public static SpineLoadResult Failure(SpineLoadError error, string message,
            Exception exception = null, string spineVersion = null)
        {
            return new SpineLoadResult(false, null, error, message ?? exception?.Message,
                exception?.GetType().FullName, spineVersion);
        }

        public static SpineLoadResult FromException(Exception exception)
        {
            if (exception == null) throw new ArgumentNullException(nameof(exception));
            if (exception is SpineLoadException loadException)
                return Failure(loadException.Error, loadException.Message, loadException, loadException.SpineVersion);
            if (exception is FileNotFoundException || exception is DirectoryNotFoundException)
                return Failure(SpineLoadError.FileNotFound, exception.Message, exception);
            if (exception is InvalidDataException)
                return Failure(SpineLoadError.InvalidData, exception.Message, exception);
            if (exception is JsonException)
                return Failure(SpineLoadError.InvalidData, exception.Message, exception);
            if (exception.Message != null && exception.Message.IndexOf("Unsupported skeleton data", StringComparison.OrdinalIgnoreCase) >= 0)
                return Failure(SpineLoadError.UnsupportedVersion, exception.Message, exception);
            if (exception is ArgumentException)
                return Failure(SpineLoadError.InvalidAtlas, exception.Message, exception);
            return Failure(SpineLoadError.Unknown, exception.Message, exception);
        }
    }

    /// <summary>加载阶段的带类型异常；用于向宿主/跨语言调用方提供稳定错误码。</summary>
    public class SpineLoadException : Exception
    {
        public SpineLoadError Error { get; }
        public string SpineVersion { get; }

        public SpineLoadException(SpineLoadError error, string message, string spineVersion = null, Exception innerException = null)
            : base(message, innerException)
        {
            Error = error;
            SpineVersion = spineVersion;
        }
    }
}
