
using System;

/// <summary>
/// ストーリースライド1枚分のデータ。
/// </summary>
[Serializable]
public class StorySlide
{
    public string backgroundPath;

    // 1つの要素が1回分の文章表示になる。
    public string[] messages;

    public StorySlide(string backgroundPath, params string[] messages)
    {
        this.backgroundPath = backgroundPath;
        this.messages = messages;
    }
}
