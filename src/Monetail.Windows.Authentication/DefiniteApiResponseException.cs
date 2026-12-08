namespace Monetail.Windows.Authentication;

/// <summary>現在の認証に対して適用できるか照合が必要な、確定したAPI応答。</summary>
public abstract class DefiniteApiResponseException(string message) : Exception(message);
