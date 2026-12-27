---
inclusion: always
---

# C# style: prefer LINQ over loops

- Write collection logic with LINQ methods (`Select`, `Where`, `SelectMany`, `GroupBy`, `ToDictionary`, `Aggregate`, `Any`, `All`, `Sum`, `OrderBy`, `Zip`) instead of `for`, `foreach` and `while` loops.
- Split a long chain into small named methods (private static where possible) so each step reads as one idea. Creating methods is encouraged.
- Keep a loop only when LINQ would be clearly worse: awaiting inside the iteration, a hot path where measurement shows a real cost, or `yield return` of a stateful sequence. Say why in a short comment.
- Do not use LINQ for side effects. To mutate state, build the items with LINQ and then apply them with one clear step (for example `ToList().ForEach(...)`) or keep the state inside a small class with one method per change.
- Do not rewrite working loops elsewhere just for style. Apply this to code you write or change.
- Behavior must stay the same after a rewrite. Run the tests.
