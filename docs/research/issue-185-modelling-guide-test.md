---
title: Test session for the modelling guide
description: How to watch a developer who does not know DDD follow the "Learn to model" guide, and what to record.
---

This sheet is for the person who runs the session for [issue #185](https://github.com/Allann/Modeller.Next/issues/185). Do not show it to the participant before the session, because it contains expected answers.

## What we want to learn

We test the guide, not the participant. The session must answer three questions:

1. Where does a developer who does not know DDD stop, guess, or read again?
2. Can they explain the ideas in their own words after the guide?
3. Which mistakes stay in a model that they write without help?

One session finds problems. It does not prove that the guide works.

## The participant

Choose a developer who:

- writes code as a part of their work, in any language;
- has not used Domain-Driven Design, and cannot say what an "aggregate" is in it;
- has not seen Modeller, this guide, or its issues.

Ask about the second point in the invitation, not in the session. Questions about DDD at the start tell the participant what to look for.

### Invitation

> I am testing a short guide that teaches developers to describe how a business works. I want to find the places where the guide is not clear. I am not testing you.
>
> You read the guide, do its steps in a browser, and say what you think while you work. You need no preparation and no installation. Please keep 90 minutes free. You can stop at any time.
>
> I will write notes without your name, and I will publish a summary. I will record the screen only if you agree.
>
> Two questions before we start: what kind of software do you write, and have you used Domain-Driven Design in a project?

The 90 minutes are an assumption, because nobody has done the full guide in a session yet.

## Before the session

- [ ] Open the [guide](https://modeller.wiki/docs/guides/learn-to-model) and the [tutorial](https://modeller.website/playground?tutorial=1) in a private browser window. Do step 1 yourself, to make sure that the checks work.
- [ ] Open the empty model from the [step 7 page](https://modeller.wiki/docs/guides/learn-to-model/7-your-own-model) and make sure that the **Problems** panel is empty.
- [ ] Copy the record table to a private file.
- [ ] Ask if you can record the screen. If the answer is no, write notes only.
- [ ] Do not deploy a change to the guide or the playground on that day.

## The session

### 1. Start

Say this:

> Please follow this guide from the start. Say aloud what you read, what you expect, and what surprises you. If something is not clear, that is a fault in the guide. I will not answer questions about the guide during the session, but I will write them down.

Give them the address of the [guide](https://modeller.wiki/docs/guides/learn-to-model) and nothing more. The first page offers two ways: the playground tutorial and the pages. Let them choose, and record the choice.

### 2. Steps 1 to 6

Do not help, and do not nod or correct. If they are silent for some time, use only these sentences:

- "What are you looking at?"
- "What do you expect to happen?"
- "What would you do if I were not here?"

If they ask you a question, say: "I will write that down. What do you think?"

**When they cannot continue:** wait until they have tried two different things, or say that they want to stop. Record it as a **stop**. Then tell them to use **Show the answer** or the full model on the page, and to continue with the next step.

### 3. Step 7

Step 7 shows what they learned, so the task list of the tutorial must not help them. Ask them to use:

- the story and the questions on the [step 7 page](https://modeller.wiki/docs/guides/learn-to-model/7-your-own-model);
- the link on that page that opens an empty model in the normal playground.

Ask them not to open **Show the sample answer** before they say that they are finished. They can go back to the pages of steps 1 to 6. The playground still shows errors and hints, because a real user also sees them. Record what they do after each hint.

**Keep the model before they close the tab.** Ask them to select **Share**, and copy the address. If the model is too large for a link, use **Download workspace**.

Then they can open the sample answer and compare. Record the differences that surprise them.

### 4. Questions at the end

Ask these before you talk about the guide. Write the answers in their words.

| Question | A good answer contains |
| --- | --- |
| What is the difference between an entity and an enumeration? | You must tell entities apart, one by one. An enumeration is a fixed list that you choose from. |
| What is the difference between a behaviour and a rule? | A behaviour is something that people do, and it can change the entity. A rule only gives an answer, and changes nothing. |
| When is a refusal an outcome, and when is it an error? | An outcome is a normal result for the business. An error is a fault in the software. |
| How do you decide if a thing gets an owner? | Remove the parent. If the thing has no meaning then, it belongs to the parent. |

The first two are in the issue. The other two test steps 4 and 6. An answer does not need the words of the guide. Record **yes**, **partly** or **no** for each one.

Last, ask: "Which one thing would you change first?"

## Record

Write one line for each event while it happens. Do not explain it yet.

| Time | Step | Event | What they looked at | What they said or did | Continued without help? |
| --- | --- | --- | --- | --- | --- |
| | | stop / guess / read again / wrong idea / hint | | | |

- **Stop:** they cannot continue.
- **Guess:** they try something and cannot say why.
- **Read again:** they go back to a sentence that they already read.
- **Wrong idea:** they continue, but with an incorrect explanation. This one is easy to miss, because nothing goes wrong on the screen.
- **Hint:** a hint shows, and they react to it or do not see it.

## Places to watch

These are guesses from reading the guide and the tutorial. Do not lead the participant to them. If nothing happens there, that is also a result.

| Step | Possible problem |
| --- | --- |
| Start | They do not know which of the two ways to choose. |
| 1 | "Member" is an entity in the library, but `member` is also the keyword for a value in an enumeration. |
| 2 | The hint after a correct answer looks like a mistake. |
| 2 | They write the stages as an enumeration, because both are fixed lists. |
| 3 | A behaviour, a transition and an outcome come at the same time. |
| 5 | They see `input` and `fact` with the same name in one rule, and do not know why both are necessary. |
| 5 | The meaning of `finding` with `false` is not clear. |
| 6 | They think that a relationship and an owner are the same. |
| 7 | They do not know which part to write first. |

## Compare the step 7 model

A different name is not a mistake. A different structure is a mistake only if the story says something else.

| Part | Look for | Hint today |
| --- | --- | --- |
| Things | A mechanic as an entity. A bicycle as an entity is correct if they can say why. | none |
| Things | Standard and urgent as booleans, stages, or entities | none |
| Things | An entity with no fields | none, candidate |
| Steps | Booleans in place of stages, for example "Is started" | none, candidate |
| Steps | A stage that nothing reaches | `hint.stage.unreached` |
| Actions | Technical names, for example "Update repair" | none |
| Endings | An action with only one outcome, where the story gives two | none, candidate |
| Conditions | A fact that means the opposite, for example "Price refused" | none |
| Conditions | A fact that no rule uses | `hint.fact.unused` |
| Conditions | A rule that no action requires | none |
| Ownership | A task without an owner, or a customer with one | none |

"Candidate" means that the hint is in the list in [issue #186](https://github.com/Allann/Modeller.Next/issues/186).

## After the session

1. Read the notes on the same day, and add what you remember.
2. For each event, write the probable cause in the guide, not in the participant.
3. Post the comment below on issue #185.
4. For each problem, correct the guide or write why you do not change it. The tutorial and the keyword help use the same words, so correct them too.
5. Delete the screen recording when the comment is complete.

### Comment for the issue

Do not include the name of the participant, their employer, or details that identify them.

```text
## Session result

Participant: a developer who writes [kind of software] and has not used DDD.
Way: [tutorial / pages / both]. Finished steps: [1 to 7]. Time: [minutes].

### Where they stopped, guessed or read again

| Step | Event | Probable cause | Correction, or reason for no change |
| --- | --- | --- | --- |

### In their own words

| Question | Correct? | What they said |
| --- | --- | --- |
| Entity and enumeration | | |
| Behaviour and rule | | |
| Outcome and error | | |
| Owner | | |

### Mistakes in the step 7 model

| Mistake | Did a hint show? | Candidate for a hint? |
| --- | --- | --- |

### The first thing that they would change

```
