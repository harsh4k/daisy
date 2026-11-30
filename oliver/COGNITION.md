# Cognition

Oliver's task loop takes an owner request, interprets the goal, resolves entities against the current world state, proposes steps, executes authorized steps, checks their effects and reports. Each goal has a requested outcome, a device or service target when needed, a deadline if applicable and success criteria.

## First implementation

Use a deterministic path for the first app launch, status and cancel flows. Handle general questions through the inference interface. Introduce a model planner after the execution path is proven. It proposes typed capabilities and bounded steps. Validate the proposal against the registry, task context and current policy before acting.

Use a small runtime-owned skill definition with a name, version, inputs, prerequisites, required grants, expected effect, verification method and failure behavior. Record which version ran. An adapter returns evidence for the effect separately from whether the command was issued. For Claude, for example, a finished turn and a passing answer rubric are separate observations.

Separate direct user intent, current observations and model inference. App text can inform a plan but cannot expand the user's instruction. Ask for clarification on material ambiguity such as two contacts with the same name. After an action fails, replan within the original goals and permissions, with finite time and step budgets. Escalate when the effect is unknown or the next step has a different authorization boundary.

## Later work

Represent goals with priorities and dependencies after multiple concurrent tasks justify them. Project an inspectable view of current capability, connectivity and blockers from registries and task state. Treat proposed learned procedures as reviewable skill versions. Promote them only after evaluation against the previous version and a way to roll back. Keep model research, reflection experiments and generalization benchmarks outside production decision authority.
