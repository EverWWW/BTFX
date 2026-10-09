namespace Sunnyou.Interconnection;

/// <summary>Diagnostic logging only; hosts localize access-denial reasons for their UI.</summary>
public interface IFourGLog
{
    void Information(string message);
    void Warning(string message);
    void Error(string message, Exception exception);
}
