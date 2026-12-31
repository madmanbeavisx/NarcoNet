package settings

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

const (
	server  = "aaaaaaaa-1111-1111-1111-111111111111"
	other   = "bbbbbbbb-2222-2222-2222-222222222222"
	admin   = "0123456789abcdef01234567"
	friend  = "abcdefabcdefabcdefabcdef"
	address = "https://1.2.3.4:6969"

	// Read by StoredRulesTests.Reads_What_The_Standalone_Client_Wrote as well.
	fixture = "../../../NarcoNet.Tests/Fixtures/standalone-settings.json"
)

func rules(value string) json.RawMessage {
	return json.RawMessage(`{"format":1,"settings":[{"file":"a.cfg","section":"S","key":"K","value":"` + value +
		`","rule":"locked","round":1,"menu":"greyed"}],"files":[{"file":"b.cfg","menu":"hidden"}],"takesOver":"manager"}`)
}

func store(t *testing.T, path, address, server, player, value string) {
	t.Helper()

	if err := Store(path, address, server, player, rules(value), nil); err != nil {
		t.Fatal(err)
	}
}

type stored struct {
	Format    int                                   `json:"format"`
	Addresses map[string]string                     `json:"addresses"`
	Servers   map[string]map[string]json.RawMessage `json:"servers"`
}

func read(t *testing.T, path string) stored {
	t.Helper()

	contents, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}

	var file stored
	if err := json.Unmarshal(contents, &file); err != nil {
		t.Fatal(err)
	}

	return file
}

func holds(file stored, server, player, value string) bool {
	return strings.Contains(string(file.Servers[server][player]), `"value": "`+value+`"`)
}

func TestWritesTheFileThatTheGameClientReads(t *testing.T) {
	path := filepath.Join(t.TempDir(), "NarcoNet_Data", "Settings.json")
	store(t, path, address+"/", server, admin, "12")

	written, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}

	expected, err := os.ReadFile(fixture)
	if err != nil {
		t.Fatal(err)
	}

	if string(written) != strings.ReplaceAll(string(expected), "\r\n", "\n") {
		t.Errorf("not the file the C# test reads:\n%s", written)
	}

	if entries, _ := os.ReadDir(filepath.Dir(path)); len(entries) != 1 {
		t.Errorf("something was left beside the file: %v", entries)
	}
}

func TestKeepsOtherServersAndPlayers(t *testing.T) {
	path := filepath.Join(t.TempDir(), "Settings.json")
	store(t, path, address, server, admin, "1")
	store(t, path, address, server, friend, "2")
	store(t, path, "https://host", other, admin, "3")
	store(t, path, address, server, admin, "4")

	file := read(t, path)
	if !holds(file, server, admin, "4") || !holds(file, server, friend, "2") || !holds(file, other, admin, "3") {
		t.Errorf("rules were lost: %v", file)
	}

	if file.Addresses[address] != server || file.Addresses["https://host:443"] != other {
		t.Errorf("addresses were lost: %v", file.Addresses)
	}
}

func TestReadsWhatTheGameClientWrote(t *testing.T) {
	path := filepath.Join(t.TempDir(), "Settings.json")
	literal := `{"format":1,"addresses":{"https://1.2.3.4:6969":"` + server + `"},"servers":{"` + strings.ToUpper(server) +
		`":{"` + strings.ToUpper(admin) + `":{"format":1,"settings":[],"files":[],"takesOver":null},"` + friend + `":` + string(rules("2")) + `}}}`
	if err := os.WriteFile(path, []byte(literal), 0o644); err != nil {
		t.Fatal(err)
	}

	store(t, path, address, server, admin, "1")

	// IDs are the same whatever their case, so there must be one entry for each.
	file := read(t, path)
	if len(file.Servers) != 1 || len(file.Servers[server]) != 2 {
		t.Errorf("an ID is there twice: %v", file.Servers)
	}

	if !holds(file, server, admin, "1") || !holds(file, server, friend, "2") {
		t.Errorf("rules were lost: %v", file)
	}
}

func TestADamagedFileIsReplaced(t *testing.T) {
	for _, damaged := range []string{"{ damaged", "null", "[]", `{"format":2}`, `{"format":1,"addresses":{"https://host":null},"servers":{"x":null}}`} {
		path := filepath.Join(t.TempDir(), "Settings.json")
		if err := os.WriteFile(path, []byte(damaged), 0o644); err != nil {
			t.Fatal(err)
		}

		store(t, path, address, server, admin, "1")

		if file := read(t, path); file.Format != 1 || !holds(file, server, admin, "1") {
			t.Errorf("%s was not replaced: %v", damaged, file)
		}
	}
}

func TestRulesOfAnotherFormatAreRefused(t *testing.T) {
	path := filepath.Join(t.TempDir(), "Settings.json")
	store(t, path, address, server, admin, "1")

	for _, wrong := range []string{`{"format":2,"settings":[],"files":[]}`, `{"format":1}`, `null`, `[]`} {
		if err := Store(path, address, server, admin, json.RawMessage(wrong), nil); err == nil {
			t.Errorf("%s should have been refused", wrong)
		}
	}

	if !holds(read(t, path), server, admin, "1") {
		t.Error("the old rules should have stayed")
	}
}

// The same cases as LaunchArgumentsTests, since the patcher looks the address up in its own spelling.
func TestNormalizesLikeTheGameClient(t *testing.T) {
	for given, expected := range map[string]string{
		"https://1.2.3.4:6969/":        "https://1.2.3.4:6969",
		" HTTPS://Spt.Example:6969 ":   "https://spt.example:6969",
		"https://host":                 "https://host:443",
		"http://host/":                 "http://host:80",
		"1.2.3.4:6969":                 "https://1.2.3.4:6969",
		"https://[::1]:6969":           "https://[::1]:6969",
		"https://host:6969/some/where": "https://host:6969",
	} {
		if got := normalize(given); got != expected {
			t.Errorf("%q became %q, not %q", given, got, expected)
		}
	}
}
