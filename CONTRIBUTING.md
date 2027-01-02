# Contributing to FLICK

Bug reports, testing, fixes and ideas are all welcome.

## Report a bug

[Open an issue](https://github.com/ZeeEmn/FLICK/issues/new) with:

- your FLICK version, Windows version and graphics card
- what you did, what you expected and what happened
- how often it happens
- a screenshot or short clip, if it helps

Check screenshots, clips and logs for private information before you post them.

## Send a change

1. For anything bigger than a small fix, open an issue first so we can agree on the approach.
2. Keep each pull request to one fix or feature.
3. Build FLICK by following [SOURCE-BUILD.md](source/SOURCE-BUILD.md).
4. Run the tests against your published build:

   ```powershell
   dotnet run --project tests/CaptureSettings -- C:/build/FLICK
   ```

5. In the pull request, explain the problem, its cause, your fix and how you tested it. Include your graphics card and Windows version for recording changes.

## Using AI

AI-assisted and agent-written code is allowed, with three rules:

- **Say so.** State in the pull request that you used AI, which tool, and what it did.
- **Understand it.** Explain the bug and your fix in your own words, without AI. Expect questions in review.
- **Test it yourself.** Run the change on a real PC. An AI saying that it works is not a test.

Pull requests that hide AI use, or whose author cannot explain them, will be closed.

## License

FLICK is licensed under [GPL-3.0-only](LICENSE). By contributing, you agree that your contribution is released under the same license. Only send code that you have the right to share, and name the source of anything you copied or adapted.
