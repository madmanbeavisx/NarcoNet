package installed_test

import (
	"os"
	"path/filepath"
	"slices"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
)

const gameClientWrote = `{"servers":{"11111111-1111-1111-1111-111111111111":` +
	`{"once":{"BepInEx/config/SAIN.cfg":2},"group":["BepInEx/plugins/AdminTool/Tool.dll"],` +
	`"exclusions":["**/*.log"]},"22222222-2222-2222-2222-222222222222":{"once":{},"group":[],"exclusions":null}}}`

func deliveredAt(t *testing.T, content string) string {
	t.Helper()

	path := filepath.Join(t.TempDir(), "Delivered.json")
	if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}

	return path
}

func TestReadsWhatTheGameClientWrote(t *testing.T) {
	path := deliveredAt(t, gameClientWrote)

	// Read, written back and read again, so a spelling lost on the way out shows too.
	for range 2 {
		record, err := installed.LoadDelivered(path)
		if err != nil {
			t.Fatal(err)
		}

		if got := record.RoundOf("11111111-1111-1111-1111-111111111111", "bepinex/config/sain.CFG"); got != 2 {
			t.Errorf("round = %d, want 2", got)
		}

		files := record.GroupFiles("11111111-1111-1111-1111-111111111111")
		if !slices.Equal(files, []string{"BepInEx/plugins/AdminTool/Tool.dll"}) {
			t.Errorf("group files = %v", files)
		}

		if got := record.Exclusions("11111111-1111-1111-1111-111111111111"); !slices.Equal(got, []string{"**/*.log"}) {
			t.Errorf("exclusions = %v", got)
		}

		if got := record.Exclusions("22222222-2222-2222-2222-222222222222"); got != nil {
			t.Errorf("exclusions = %v, want none noted", got)
		}

		if err := installed.SaveDelivered(path, record, nil); err != nil {
			t.Fatal(err)
		}
	}

	left, err := os.ReadDir(filepath.Dir(path))
	if err != nil || len(left) != 1 {
		t.Errorf("only the record itself should be left, got %v, %v", left, err)
	}
}

func TestAMissingDeliveredRecordIsEmpty(t *testing.T) {
	if _, err := installed.LoadDelivered(filepath.Join(t.TempDir(), "none.json")); err != nil {
		t.Errorf("a missing record is not a damaged one: %v", err)
	}
}

func TestADamagedDeliveredRecordIsReported(t *testing.T) {
	for _, content := range []string{"", "null", `{"servers":`, `{"servers":null}`, `{"servers":{"x":null}}`} {
		record, err := installed.LoadDelivered(deliveredAt(t, content))
		if err == nil {
			t.Errorf("%q should be reported", content)
		}

		if record == nil {
			t.Errorf("%q should still give an empty record", content)
		}
	}
}
