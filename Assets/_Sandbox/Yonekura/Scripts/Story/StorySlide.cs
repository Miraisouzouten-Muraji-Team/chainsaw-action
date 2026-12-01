using System;

/// <summary>
/// ストーリースライド1枚分のデータ。
/// </summary>
[Serializable]
public class StorySlide
{
    public string backgroundPath;
    public string message;

    public StorySlide(string backgroundPath, string message)
    {
        this.backgroundPath = backgroundPath;
        this.message = message;
    }
}
