"""Fail unless every job that had to run succeeded. Reads toJSON(needs) from $NEEDS.

A selected project reports through the job project-<id>, or through the mise matrix.
"""

import json
import os
import sys

REQUIRED = ("select", "tools", "secrets", "site")


def problems(needs: dict) -> list[str]:
    found = []
    must_succeed = {job: "it always runs" for job in REQUIRED}
    if needs.get("select", {}).get("result") == "success":
        try:
            outputs = needs["select"]["outputs"]
            selected, mise = json.loads(outputs["all"]), json.loads(outputs["mise"])
        except (KeyError, ValueError) as error:
            found.append(f"select: succeeded without a readable selection ({error!r})")
        else:
            if mise:
                must_succeed["mise"] = f"{', '.join(mise)} was selected"
            for project in set(selected) - set(mise):
                must_succeed[f"project-{project}"] = f"{project} was selected"

    for job in sorted(must_succeed.keys() | needs.keys()):
        result = needs.get(job, {}).get("result", "absent")
        if job in must_succeed and result != "success":
            found.append(f"{job}: {result}, but {must_succeed[job]}")
        elif result not in ("success", "skipped"):
            found.append(f"{job}: {result}")
    return found


if __name__ == "__main__":
    needs = json.loads(os.environ["NEEDS"])
    found = problems(needs)
    for problem in found:
        print(f"gate: {problem}")
    if not found:
        print("gate: " + ", ".join(f"{job} {need['result']}" for job, need in sorted(needs.items())))
    sys.exit(bool(found))
