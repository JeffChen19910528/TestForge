# Pipeline designer

**Pipelines → New pipeline** (or *Edit*). The **Designer** and **YAML** tabs show the same definition; switching
converts between them.

- General: name, release version, workspace, parallel job limit, environment profile, variables, parameters, triggers.
- Stages: add, rename, reorder, delete; choose what a stage runs after; mark its jobs parallel; add a condition.
- Jobs: add, edit (type and type-specific fields, timeout, retries, artifacts, condition), reorder, delete.
- **Validate** lists every problem, or the execution order as waves of jobs that can run together.
- **Import YAML** / **Export YAML** exchange files; the pipeline list can duplicate and delete pipelines.

Comments in hand-written YAML are not kept once the designer rewrites the document.

![Designer](../screenshots/designer.png)
