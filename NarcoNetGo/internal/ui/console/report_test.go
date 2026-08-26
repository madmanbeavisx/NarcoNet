package console

import (
	"io"
	"os"
	"strings"
	"testing"
)

// captured runs something with stdout redirected, and returns what it printed.
func captured(t *testing.T, run func()) string {
	t.Helper()

	read, write, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}

	stdout := os.Stdout
	os.Stdout = write

	done := make(chan string, 1)

	go func() {
		text, _ := io.ReadAll(read)
		done <- string(text)
	}()

	run()

	_ = write.Close()
	os.Stdout = stdout

	return <-done
}

func TestAFactPrintsTheWayItAlwaysHas(t *testing.T) {
	// These lines used to be built with Detailf("install: %s", …). They are structured now so a
	// window can lay them out, and a terminal must not be able to tell.
	printed := captured(t, func() {
		NewReporter(false).Fact("install", `C:\spt410`)
	})

	if printed != "  install: C:\\spt410\n" {
		t.Errorf("printed %q, want two spaces then 'install: C:\\spt410'", printed)
	}
}

func TestAFactIsHeldBackWhenQuiet(t *testing.T) {
	// Quiet reports problems and the summary. A fact is neither, and it was a detail before.
	printed := captured(t, func() {
		NewReporter(true).Fact("install", `C:\spt410`)
	})

	if printed != "" {
		t.Errorf("printed %q, want nothing", printed)
	}
}

func TestAFactReadsTheSameAsTheDetailItReplaced(t *testing.T) {
	fact := captured(t, func() { NewReporter(false).Fact("server", "Figaro (figaro.home.arpa:6969)") })
	detail := captured(t, func() { NewReporter(false).Detail("server: Figaro (figaro.home.arpa:6969)") })

	if fact != detail {
		t.Errorf("fact printed %q, the detail it replaced printed %q", fact, detail)
	}

	if !strings.Contains(fact, "server: Figaro") {
		t.Errorf("printed %q", fact)
	}
}
