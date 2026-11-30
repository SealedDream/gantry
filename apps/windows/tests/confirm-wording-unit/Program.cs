using Bastion.Shell;

var failures = 0;
void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) failures++; }

Check("a short question is the title", ConfirmWording.Question("Suspend web?") == "Suspend web?");
Check("its first word is the button", ConfirmWording.Verb("Suspend web?") == "Suspend");
Check("a particle stays with the verb", ConfirmWording.Verb("Shut down web? VMware Tools asks the guest to shut down.") == "Shut Down");
Check("Power off keeps off", ConfirmWording.Verb("Power off web? This is forced.") == "Power Off");
Check("a two-word question has no particle", ConfirmWording.Verb("Start up?") == "Start");
Check("the question ends at its ?", ConfirmWording.Question("Reset web? This is forced, like pressing reset.") == "Reset web?");
Check("text with no question has no title", ConfirmWording.Question("Run the statements.") is null);
Check("a sentence before the ? is not a title", ConfirmWording.Question("This drops data. Go on?") is null);
Check("a long question stays in the body", ConfirmWording.Question(new string('x', 90) + "?") is null);
Check("a line break before the ? is not a title", ConfirmWording.Question("one\ntwo?") is null);
Check("a very long verb falls back", ConfirmWording.Verb(new string('y', 30) + " web?") is null);

return failures;
