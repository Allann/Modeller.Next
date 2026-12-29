'use client';

import { LIBRARY_STORY, OWN_MODEL_STEP, REPAIR_STORY, TUTORIAL_STEPS, type TutorialModel } from '@/lib/playground/tutorial';

export function TutorialPanel({
  step,
  model,
  hasProblems,
  answerShown,
  onStepChange,
  onShowAnswer,
  onRestoreOwnModel,
}: {
  step: number;
  // The last model without mistakes, so that the checks do not jump while the learner types.
  model: TutorialModel | undefined;
  hasProblems: boolean;
  answerShown: boolean;
  onStepChange: (step: number) => void;
  onShowAnswer: () => void;
  onRestoreOwnModel: () => void;
}) {
  const current = TUTORIAL_STEPS[step];
  const results = current.checks.map((check) => ({ task: check.task, done: !!model && check.passes(model) }));
  const complete = !hasProblems && results.every((result) => result.done);
  const isLast = step === OWN_MODEL_STEP;

  return (
    <section className="tutorial" aria-label="Tutorial">
      <p className="tutorial-progress">Step {step + 1} of {TUTORIAL_STEPS.length}</p>
      <h2>{current.title}</h2>
      <p className="tutorial-question">{current.question}</p>
      <details key={isLast ? 'repair' : 'library'} open={step === 0 || isLast}>
        <summary>The story</summary>
        <blockquote>{isLast ? REPAIR_STORY : LIBRARY_STORY}</blockquote>
      </details>
      <p>{current.explanation}</p>
      {current.example && (
        <details key={current.title}>
          <summary>Show an example from a car shop</summary>
          <pre>{current.example}</pre>
        </details>
      )}
      <h3>Your task</h3>
      <ul className="tutorial-checks">
        {results.map((result) => (
          <li key={result.task} className={result.done ? 'done' : undefined}>
            <span role="img" aria-label={result.done ? 'Done' : 'Not done'}>{result.done ? '✓' : '○'}</span>
            {result.task}
          </li>
        ))}
      </ul>
      <p className="tutorial-result" aria-live="polite">
        {hasProblems
          ? 'The model has a problem. Correct it first: the Problems panel below the editor tells you where it is.'
          : complete
            ? isLast ? 'You finished the seven steps.' : 'This step is complete.'
            : ''}
      </p>
      <div className="tutorial-actions">
        {step > 0 && <button onClick={() => onStepChange(step - 1)}>Back</button>}
        {!isLast && <button className="primary" disabled={!complete} onClick={() => onStepChange(step + 1)}>Next step</button>}
        {answerShown
          ? <button onClick={onRestoreOwnModel}>Go back to my model</button>
          : <button onClick={onShowAnswer}>Show the answer</button>}
      </div>
      <a href={`https://modeller.wiki/docs/guides/learn-to-model/${current.guidePage}`} target="_blank" rel="noreferrer">
        Read more about this step
      </a>
      {isLast && complete && (
        <a href="https://modeller.wiki/docs/getting-started/quick-start" target="_blank" rel="noreferrer">
          Make a model in your own project
        </a>
      )}
    </section>
  );
}
