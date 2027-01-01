# Contributing to Rise Player for Windows

Thanks for wanting to help! This guide covers reporting issues, suggesting ideas and contributing code. The [Mac version](https://github.com/raynedotstudio/rise-player-swift/blob/main/docs/CONTRIBUTING.md) has a matching guide.

## Ways to help

- [Report a bug or suggest a feature](https://github.com/raynedotstudio/rise-player-windows/issues/new/choose).
- [Translate Rise Player on Crowdin](https://crowdin.com/project/rise-media-player). You don't need to know how to code.
- Fix a bug or build a feature. You don't need to be on our team.

## Issues

- Search for an existing issue before opening a new one.
- For bugs, check that it still happens after you restart the app, and list the steps to make it happen again.
- Include your versions of Rise Player and Windows. You can copy both with **Copy version details** in **Settings > About**.
- Add screenshots, videos or mockups if they'd make it clearer.
- Leave the `triage-approved` and `help wanted` labels to our team.
- Report bugs in the core here too, even if they also happen on a Mac.

We might close an issue if there isn't enough detail to work with.

## Before you start on code

1. Get the app running with the [building instructions](BUILD.md).
2. Find or open an issue for what you'd like to do. Your pull request might be closed if it doesn't have one.
3. Comment on the issue to say that you're working on it, so that nobody does the same work twice.

Issues labelled `triage-approved` or `help wanted` have been checked by our team, and are a good place to start. You can work on others too, but they're a lower priority.

## Where your change goes

This repository is for the interface. Anything else, like the library, queue and playback, goes in [rise-player-core](https://github.com/raynedotstudio/rise-player-core), so that both the Windows and Mac versions get it.

If your change needs both, open a pull request in each and link them together.

## Writing code

- Follow Microsoft's [C# coding conventions](https://learn.microsoft.com/en-us/dotnet/csharp/fundamentals/coding-style/coding-conventions).
- For anything people see, follow Microsoft's [Windows design guidelines](https://learn.microsoft.com/en-us/windows/apps/design/).
- Check for an existing control, helper or extension method before adding a new one. If yours will be used in several places, put it in a helper class.
- Most of the app uses the Model-View-ViewModel (MVVM) pattern, so it helps to know it.
- Not sure where something goes? There's a [guide to the folders](BUILD.md#finding-your-way).

## Pull requests

- Work in a fork, and open your pull request from there so that everyone can see it.
- Start the title with "Feature:" or "Fix:".
- Fill in the template, including the issue it closes and how you tested it.
- Keep each pull request to one change, as smaller ones are quicker to review.
- If your change would be useful on Mac too, say so in the description.

## Licence

Rise Player is licensed under [GPLv3](LICENSE), and so is anything you contribute to it.
