# Izolowana próba samego planu. Nie ładuje HTTP ani kodu wykonującego operacje.
import pathlib, textwrap, collections
src = pathlib.Path(".github/workflows/weekly-cleanup.yml").read_text(encoding="utf-8").splitlines()
plan_src = textwrap.dedent("\n".join(src[67:85]))
assert plan_src.startswith("def plan(")
context = {"__builtins__": {"set":set, "list":list, "enumerate":enumerate},
           "defaultdict":collections.defaultdict,"current":99}
exec(plan_src, context)
for n in (0,1,2,3):
    releases = {k:dict(id=k, published_at=f"2026-12-0{k}", draft=False, prerelease=(k>1))
                for k in range(1,n+2)}
    runs = {k:dict(id=k, workflow_id=7, created_at=f"2026-12-0{k}", status="completed",
                   conclusion="failure" if k==8 else "success") for k in range(1,9)}
    old,failed,planned = context["plan"](runs,releases)
    print("prereleases",n,"planned releases",sorted(planned),
          "stable 1 retained",1 not in planned,"old",sorted(old),"failed",sorted(failed))
