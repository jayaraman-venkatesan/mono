# Qualifies bare #N so that old messages never link to this repository's issues.
while (<STDIN>) {
    s{(?<![\w/&])#(\d+)\b}{$ENV{REPO}#$1}g;
    print;
}
