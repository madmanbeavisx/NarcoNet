package console

import (
	"bufio"
	"context"
	"errors"
	"fmt"
	"os"
	"strconv"
	"strings"

	"golang.org/x/term"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/shortcut"
)

// Chooser asks the person at the terminal, when there is one.
type Chooser struct{}

// ChooseServer asks which server to sync against.
//
// Only when there is a terminal to ask at. A headless or scripted run gets the error, which names
// the flag and lists the choices.
func (Chooser) ChooseServer(ctx context.Context, ambiguous *gameroot.AmbiguousServerError) (gameroot.Server, error) {
	if !stdinIsTerminal() {
		return gameroot.Server{}, ambiguous
	}

	fmt.Println("\nYour launcher has more than one server, and it has not recorded which you last")
	fmt.Println("played on. Which should this sync against?")
	fmt.Println()

	for index, server := range ambiguous.Servers {
		fmt.Printf("  %d. %s\n", index+1, server)
	}

	chosen, err := readChoice(len(ambiguous.Servers))
	if err != nil {
		return gameroot.Server{}, err
	}

	server := ambiguous.Servers[chosen]
	confirmChoice(ctx, server)

	return server, nil
}

func readChoice(count int) (int, error) {
	reader := bufio.NewReader(os.Stdin)

	for attempt := 0; attempt < 3; attempt++ {
		fmt.Printf("\nNumber [1-%d]: ", count)

		line, err := reader.ReadString('\n')
		if err != nil {
			return 0, fmt.Errorf("reading your answer: %w", err)
		}

		choice, err := strconv.Atoi(strings.TrimSpace(line))
		if err == nil && choice >= 1 && choice <= count {
			return choice - 1, nil
		}

		fmt.Printf("  Not one of the options.\n")
	}

	return 0, errors.New("no valid choice after three tries — pass --server-name instead")
}

// confirmChoice reports the choice and offers a shortcut for it.
//
// A shortcut rather than a saved default: one executable serves every server, and which one you
// meant stays visible in the thing you clicked. Saving a default here would pin this install to one
// server and quietly stop asking, which is hard to undo if you do not know it happened.
func confirmChoice(ctx context.Context, server gameroot.Server) {
	name := server.Name
	if name == "" {
		name = server.ServerID
	}

	target := shortcut.Target{
		Label:       "NarcoNet Sync",
		ServerName:  name,
		Description: "Sync NarcoNet against " + name + " before starting the game",
	}

	say := shortcut.Say(target)

	fmt.Printf("\nSyncing against %s.\n\n", server)
	fmt.Printf("NarcoNetSync can use every server — %s is how you pick\n", say.Noun)
	fmt.Printf("one without being asked. %s\n", say.Holds)
	fmt.Printf("\n    --server-name %q\n", name)

	fmt.Printf("\n%s [Y/n]: ", say.Question)

	answer, err := bufio.NewReader(os.Stdin).ReadString('\n')
	if err == nil && strings.HasPrefix(strings.ToLower(strings.TrimSpace(answer)), "n") {
		return
	}

	executable, err := os.Executable()
	if err != nil {
		fmt.Printf("  Could not work out where this executable is: %v\n", err)
		return
	}

	target.Executable = executable

	path, err := shortcut.Create(ctx, target)
	if err != nil {
		fmt.Printf("  Could not create it: %v\n", err)
		fmt.Println("  Make one by hand and add the flag above to its Target.")

		return
	}

	fmt.Printf("  Created %s\n", path)
	fmt.Println("  " + say.Use)
	fmt.Println("  " + say.Another)
}

// stdinIsTerminal reports whether there is someone to ask. A character-device check is not enough:
// /dev/null is one too, which is what a service or a test gets.
func stdinIsTerminal() bool {
	return term.IsTerminal(int(os.Stdin.Fd()))
}

var _ runner.Chooser = Chooser{}
