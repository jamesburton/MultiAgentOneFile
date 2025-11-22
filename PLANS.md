\## 3. PLANS.md



```md

\# ExecPlans (PLANS)



ExecPlans are long-lived, human-readable plans that describe multi-step work in this repository.

They are intended to be understandable by both humans and AI agents.



Use an ExecPlan when:



\- Work is \*\*complex\*\*, \*\*risky\*\*, or likely to span multiple sessions.

\- Multiple agents or people may contribute to the same feature or refactor.

\- We need a clear written record of design decisions and trade-offs.



---



\## 1. Location \& Naming



ExecPlans live in:



\- `.agents/\_template/PLAN.md` – canonical template.

\- `.agents/<agent-name>/PLAN.md` – active plan for a given agent or feature.



You may create additional plans for sub-features if needed, but keep the structure simple and predictable.



---



\## 2. Lifecycle of an ExecPlan



1\. \*\*Draft\*\*

&nbsp;  - Define the problem, constraints, and context.

&nbsp;  - Sketch possible approaches.

&nbsp;  - Identify unknowns and risks.



2\. \*\*Refine\*\*

&nbsp;  - Choose an approach.

&nbsp;  - Break the work into steps.

&nbsp;  - Define acceptance criteria and test strategy.



3\. \*\*Execute\*\*

&nbsp;  - Work through the steps.

&nbsp;  - Keep the plan updated as you learn more.



4\. \*\*Close\*\*

&nbsp;  - Mark completed steps as done.

&nbsp;  - Capture final notes, follow-ups, and lessons learned.

&nbsp;  - Link to relevant PRs, documents, and tickets.



Agents should treat the ExecPlan as the \*\*source of truth\*\* for multi-step work.

When reality diverges from the plan, \*update the plan\*.



---



\## 3. Template



New plans should follow (or extend) the template in `.agents/\_template/PLAN.md`.



High-level sections:



1\. \*\*Overview\*\*

2\. \*\*Context \& Constraints\*\*

3\. \*\*Approach\*\*

4\. \*\*Implementation Steps\*\*

5\. \*\*Risks \& Mitigations\*\*

6\. \*\*Testing \& Validation\*\*

7\. \*\*Rollout \& Monitoring\*\*

8\. \*\*Notes \& Follow-ups\*\*



You can copy the template from `.agents/\_template/PLAN.md` and adapt it to the specific agent or feature.



---



\## 4. Expectations for Agents



When an AI agent is instructed to use ExecPlans, it should:



1\. Read the relevant `PLAN.md` before making changes.

2\. Update the plan to reflect:

&nbsp;  - Decisions made

&nbsp;  - Steps completed

&nbsp;  - Newly discovered constraints

3\. Avoid making large, unplanned changes without first updating the plan.



If no plan exists for a large piece of work, the agent should propose creating one using the template.



