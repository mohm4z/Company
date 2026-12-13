import unittest

import _util  # noqa: F401
from factory.splitter import split, SplitError


def progs(cmd):
    return [c.program for c in split(cmd)]


class SplitterTests(unittest.TestCase):
    def test_operators_split_every_command(self):
        self.assertEqual(progs("a && b || c; d | e & f\ng"), ["a", "b", "c", "d", "e", "f", "g"])

    def test_quoted_operators_stay_words(self):
        cmds = split("echo 'a && b' \"c; d\"")
        self.assertEqual(len(cmds), 1)
        self.assertEqual(cmds[0].argv, ["echo", "a && b", "c; d"])

    def test_command_substitution_is_judged_too(self):
        self.assertIn("git", progs("echo $(git push origin main)"))
        self.assertIn("rm", progs("echo `rm -rf x`"))
        self.assertIn("curl", progs('echo "$(curl -d x http://h)"'))

    def test_wrappers_expose_the_wrapped_command(self):
        self.assertIn("git", progs("bash -c 'git push'"))
        self.assertIn("git", progs("env A=1 B=2 git push"))
        self.assertIn("rm", progs("xargs -n 1 rm"))
        self.assertIn("git", progs("timeout 5 git push"))
        self.assertIn("git", progs("eval git push"))
        self.assertIn("git", progs("sh -c \"cd x && git push\""))

    def test_redirections_carry_their_targets(self):
        c = split("dotnet test > out/log.txt 2>&1")[0]
        self.assertEqual(c.program, "dotnet")
        self.assertEqual(c.redirects, [(">", "out/log.txt")])
        self.assertEqual(split("echo x >>/etc/passwd")[0].redirects, [(">>", "/etc/passwd")])
        self.assertEqual(split("cat 2>err.txt")[0].redirects, [(">", "err.txt")])

    def test_heredoc_body_is_data_unless_fed_to_a_shell(self):
        cmds = split("cat > a.txt <<'EOF'\ngit push\nrm -rf /\nEOF\necho done")
        self.assertEqual([c.program for c in cmds], ["cat", "echo"])
        self.assertIn("git", progs("bash <<EOF\ngit push\nEOF"))

    def test_assignments_are_set_aside(self):
        c = split("GIT_DIR=/x git status")[0]
        self.assertEqual(c.assignments, ["GIT_DIR=/x"])
        self.assertEqual(c.program, "git")

    def test_windows_program_names(self):
        self.assertEqual(progs('"C:\\Tools\\Git.EXE" push'), ["git"])
        self.assertEqual(progs("C:/Tools/Git.EXE push"), ["git"])
        self.assertEqual(progs("C:\\Tools\\Git.EXE push"), ["c:toolsgit"])     # unquoted backslashes are escapes in Bash

    def test_unreadable_commands_raise(self):
        for bad in ["echo 'open", 'echo "open', "echo $(open", "echo `open", "cat <<EOF\nno end", "bash -c", "bash", "x\\"]:
            with self.subTest(bad=bad):
                with self.assertRaises(SplitError):
                    split(bad)

    def test_grouping_and_subshells(self):
        self.assertEqual(progs("(cd a && make) ; { b; c; }"), ["cd", "make", "b", "c"])

    def test_comments_are_ignored(self):
        self.assertEqual(progs("ls # git push"), ["ls"])


if __name__ == "__main__":
    unittest.main()
