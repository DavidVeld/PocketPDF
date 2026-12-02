namespace PurpleStreamPDF.Core.Tests;

public class ShortcutTests
{
    [Fact]
    public void Defaults_have_no_clashes_and_round_trip_through_the_file()
    {
        var defaults = ShortcutMap.Defaults();
        Assert.Null(defaults.Problem());
        Assert.Equal(["CO", "CC"], defaults.KeysOf("Copy"));

        var read = ShortcutMap.Parse(defaults.Format(), out bool complete);
        Assert.True(complete);
        Assert.Equal(defaults.Format(), read.Format());
    }

    [Fact]
    public void A_file_keeps_its_own_keys_and_gets_the_new_commands()
    {
        var map = ShortcutMap.Parse("# mine\nMove = mx # moves\nCopy =\nNotACommand = QQ\nRotate = R2\n", out bool complete);
        Assert.False(complete); // most commands are missing: the file gets written again
        Assert.Equal(["MX"], map.KeysOf("Move"));
        Assert.Empty(map.KeysOf("Copy"));
        Assert.Equal(["RO"], map.KeysOf("Rotate")); // R2 isn't letters: the default stays
        Assert.Equal(["DM"], map.KeysOf("Mirror"));
    }

    [Fact]
    public void Problem_names_letters_on_two_commands()
    {
        var map = ShortcutMap.Defaults();
        map.Set("Copy", ["MV"]);
        Assert.Contains("MV", map.Problem());
    }

    [Fact]
    public void Reader_runs_a_command_on_its_last_letter_and_waits_when_it_could_go_on()
    {
        var map = ShortcutMap.Defaults();
        var reader = new KeySequenceReader(map);
        var now = new DateTime(2026, 1, 1);
        Assert.Equal((true, null), reader.Type('m', now));
        Assert.Equal((true, "Move"), reader.Type('v', now.AddMilliseconds(200)));

        Assert.Equal((false, null), reader.Type('Q', now.AddSeconds(1))); // no shortcut starts with Q: left alone
        Assert.Equal((true, null), reader.Type('T', now.AddSeconds(2)));
        Assert.Equal((true, null), reader.Type('M', now.AddSeconds(2.2))); // TM is nothing: M starts again
        Assert.Equal((true, "Move"), reader.Type('V', now.AddSeconds(2.4)));
        Assert.Equal((true, null), reader.Type('C', now.AddSeconds(3)));
        Assert.Equal((true, null), reader.Type('O', now.AddSeconds(5))); // too slow: O starts afresh (OF)

        map.Set("Measure", ["M"]);
        reader = new KeySequenceReader(map);
        Assert.Equal((true, null), reader.Type('M', now)); // M runs Measure, but MV could follow
        Assert.Equal("Measure", reader.Paused());
        Assert.Equal((true, null), reader.Type('M', now.AddSeconds(1)));
        Assert.Equal((true, "Move"), reader.Type('V', now.AddSeconds(1.2)));
    }
}
