// Command narconetsync brings an SPT install in step with its server before the game starts.
//
// The in-game plugin can only sync after BepInEx has loaded every plugin DLL, so a changed plugin is
// locked and needs a restart. Running beforehand solves that.
package main

import (
	"context"
	"errors"
	"fmt"
	"os"
	"os/signal"
	"syscall"

	flags "github.com/jessevdk/go-flags"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/ui/console"
)

func main() {
	options, err := runner.ParseOptions(os.Args[1:])
	if err != nil {
		var flagsErr *flags.Error
		if errors.As(err, &flagsErr) && errors.Is(flagsErr.Type, flags.ErrHelp) {
			return
		}

		fail(options, err)
	}

	if options.Version {
		fmt.Println("NarcoNetSync", runner.Version)
		return
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	if err := runner.Run(ctx, options, console.NewReporter(options.Quiet), console.Chooser{}, runner.Always{}); err != nil {
		fail(options, err)
	}

	pause(options)
}

func fail(options runner.Options, err error) {
	fmt.Fprintln(os.Stderr, "NarcoNetSync:", err)
	pause(options)
	os.Exit(1)
}

// pause keeps a double-clicked console window on screen long enough to read.
func pause(options runner.Options) {
	if options.NoPause {
		return
	}

	fmt.Print("\nPress Enter to close.")

	var discard string
	_, _ = fmt.Scanln(&discard)
}
