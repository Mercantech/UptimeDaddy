package discordworker

import (
	"strings"
	"testing"
)

func TestSkudUdCredits(t *testing.T) {
	message := buildSkudUdMessage()
	for _, credit := range []string{
		"[Skud ud til udviklerne](https://youtu.be/Hbqz2iEZN10?t=248)",
		"[Daniel](https://github.com/Danielsteenberg-bot) skabte det visuelle design og UptimeDaddy-figuren",
		"[Kevin](https://github.com/KevinNielsen00)",
		"[Kim](https://github.com/krixzy)",
		"[Mathias](https://github.com/MAGS-GH)",
	} {
		if strings.Count(message, credit) != 1 {
			t.Errorf("expected exactly one %q in %q", credit, message)
		}
	}
}
