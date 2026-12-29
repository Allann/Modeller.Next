// The seven steps of the "Learn to model" guide as tasks in the playground (issue #186). A step has no
// analysis of its own: each check reads the response that the playground already gets for every edit.
import type { ApiDiagnostic, SemanticOutlineItemDto, WorkspaceDocumentDto } from './api-client';

export interface TutorialModel {
  outline: readonly SemanticOutlineItemDto[];
  hints: readonly ApiDiagnostic[];
  documents: readonly WorkspaceDocumentDto[];
}

export interface TutorialCheck {
  task: string;
  passes: (model: TutorialModel) => boolean;
}

export interface TutorialStep {
  title: string;
  guidePage: string;
  question: string;
  explanation: string;
  // From a different business, so that it shows the syntax but not the answer.
  example: string;
  checks: readonly TutorialCheck[];
}

export const LIBRARY_STORY =
  'A member asks for a loan. We approve the loan if the member has no overdue books. If the member has overdue books, we refuse the loan. The member can have more than one book in the same loan. When the books come back, the loan is finished.';

export const REPAIR_STORY =
  "We repair bicycles. A customer brings a bicycle, and we write down the customer's name and telephone number, which bicycle it is, and the date. Each repair is standard or urgent. A repair can have many tasks, for example \"Replace the chain\". The repair waits until a mechanic starts it. We start only if the customer accepted the price. If not, we do not start. The repair is finished when the customer collects the bicycle.";

const same = (left: string, right: string) => left.trim().toLowerCase() === right.trim().toLowerCase();

function find(model: TutorialModel, kind: string, name: string, owner?: SemanticOutlineItemDto): SemanticOutlineItemDto | undefined {
  return model.outline.find((item) => item.kind === kind && same(item.name, name) && (!owner || item.ownerId === owner.id));
}

function children(model: TutorialModel, kind: string, owner: SemanticOutlineItemDto): SemanticOutlineItemDto[] {
  return model.outline.filter((item) => item.kind === kind && item.ownerId === owner.id);
}

function ofKind(model: TutorialModel, kind: string): SemanticOutlineItemDto[] {
  return model.outline.filter((item) => item.kind === kind);
}

// True when the parent exists and has a child with each of the names.
function has(parentKind: string, parent: string, childKind: string, ...names: string[]) {
  return (model: TutorialModel) => {
    const owner = find(model, parentKind, parent);
    return !!owner && names.every((name) => !!find(model, childKind, name, owner));
  };
}

const exists = (kind: string, name: string) => (model: TutorialModel) => !!find(model, kind, name);
const noHint = (model: TutorialModel, code: string) => !model.hints.some((hint) => hint.code === code);
const reachesEachStage = (model: TutorialModel) => ofKind(model, 'Transition').length > 0 && noHint(model, 'hint.stage.unreached');

// The outline does not show which rule an action requires, so this check reads the line in the source.
// The model compiled, so the line is in a behaviour and the rule exists.
function requiresRule(model: TutorialModel, ruleName?: string): boolean {
  const required = model.documents.flatMap((document) =>
    [...document.content.matchAll(/^[ \t]*requires[ \t]+"([^"]+)"/gm)].map((match) => match[1]));
  return required.some((name) => (ruleName ? same(name, ruleName) : !!find(model, 'Rule', name)));
}

export const TUTORIAL_STEPS: readonly TutorialStep[] = [
  {
    title: 'Things',
    guidePage: '1-things',
    question: 'What do you track one by one, and what do you need to know about it?',
    explanation:
      'Two members can have the same name, but they are two different people. Write an entity for each thing that the librarian must tell apart, and a field for each detail that the library needs. Write an answer that comes from a fixed list as an enumeration.',
    example: `entity Car
  field Colour
    type enumeration "Colour"
  end
  field Sold on
    type date
    optional
  end
end

enumeration Colour
  member Red
    value 1
  end
end`,
    checks: [
      { task: 'Add the entity Member.', passes: exists('Entity', 'Member') },
      { task: 'Give Member the fields Name and Membership type.', passes: has('Entity', 'Member', 'Field', 'Name', 'Membership type') },
      { task: 'Add the enumeration Membership type with the members Adult and Child.', passes: has('Enumeration', 'Membership type', 'EnumerationMember', 'Adult', 'Child') },
      { task: 'Add the entity Loan with the fields Requested on and Due date.', passes: has('Entity', 'Loan', 'Field', 'Requested on', 'Due date') },
    ],
  },
  {
    title: 'Steps',
    guidePage: '2-steps',
    question: 'What steps does it move through?',
    explanation:
      'A loan changes with time, and it is always in exactly one step. Write the steps in a lifecycle block in the entity. When this step is complete, the Problems panel shows a hint: no behaviour moves the loan. That is correct, and step 3 answers it.',
    example: `lifecycle Car steps
  stage In stock
  stage Sold
end`,
    checks: [
      {
        task: 'Give Loan a lifecycle with the stages Requested, Active and Returned.',
        passes: (model) => {
          const loan = find(model, 'Entity', 'Loan');
          return !!loan && children(model, 'Lifecycle', loan).some((lifecycle) =>
            ['Requested', 'Active', 'Returned'].every((stage) => !!find(model, 'LifecycleStage', stage, lifecycle)));
        },
      },
    ],
  },
  {
    title: 'Actions',
    guidePage: '3-actions',
    question: 'What do people do to it?',
    explanation:
      'Look for the verbs in the story. Write each action as a behaviour, and use a transition to say which step the loan leaves and which step it goes to.',
    example: `behaviour Sell car
  for "Car"
  outcome Car sold
  end
  transition Car leaves the shop
    lifecycle "Car steps"
    from "In stock"
    to "Sold"
    outcome "Car sold"
  end
end`,
    checks: [
      { task: 'Add the behaviour Approve loan.', passes: exists('Behaviour', 'Approve loan') },
      { task: 'Add the behaviour Return loan.', passes: exists('Behaviour', 'Return loan') },
      { task: 'Move the loan to Active and to Returned with a transition in each behaviour.', passes: reachesEachStage },
    ],
  },
  {
    title: 'Endings',
    guidePage: '4-endings',
    question: 'How can that action end?',
    explanation:
      'A refusal is not an error in the program. It is a normal day at the library, so it is an outcome too. A refused loan does not move, so this ending needs no transition.',
    example: `behaviour Sell car
  for "Car"
  outcome Car sold
  end
  outcome Buyer changed their mind
  end
end`,
    checks: [
      {
        task: 'Give Approve loan a second outcome: Loan refused.',
        passes: (model) => {
          const approve = find(model, 'Behaviour', 'Approve loan');
          return !!approve && !!find(model, 'Outcome', 'Loan refused', approve) && children(model, 'Outcome', approve).length > 1;
        },
      },
    ],
  },
  {
    title: 'Conditions',
    guidePage: '5-conditions',
    question: 'What must be true first?',
    explanation:
      'Write the information that you need as a fact, and the decision as a rule. Then the action requires the rule. Write the fact so that true permits the action, and read the rule aloud to check its meaning.',
    example: `fact Buyer has paid
  type truth
end

rule Check that the car can leave
  input "Buyer has paid"
  when all
    fact "Buyer has paid"
  end
  conclusion Car can leave
  end
  finding "Buyer has paid" false sale.not-paid
end

behaviour Sell car
  for "Car"
  requires "Check that the car can leave"
end`,
    checks: [
      { task: 'Add the fact Member has no overdue books.', passes: exists('Fact', 'Member has no overdue books') },
      {
        task: 'Add the rule Check that the member can borrow, and use the fact in it.',
        passes: (model) => !!find(model, 'Rule', 'Check that the member can borrow') && ofKind(model, 'Fact').length > 0 && noHint(model, 'hint.fact.unused'),
      },
      { task: 'Make Approve loan require the rule.', passes: (model) => requiresRule(model, 'Check that the member can borrow') },
    ],
  },
  {
    title: 'Ownership',
    guidePage: '6-ownership',
    question: 'Does it have a meaning without its parent?',
    explanation:
      'A loan is for one member, and it contains many books. Remove the loan: the member still has a meaning, but "the second book of the loan" does not. Thus the loan owns its items, but it does not own the member.',
    example: `entity Car
  relationship Seller
    target "Person"
    cardinality one
  end
  relationship Wheels
    target "Wheel"
    cardinality many
  end
end

entity Wheel
  owner "Car"
end`,
    checks: [
      { task: 'Add the entity Loan item with the field Book title.', passes: has('Entity', 'Loan item', 'Field', 'Book title') },
      { task: 'Make Loan the owner of Loan item.', passes: (model) => {
        const loan = find(model, 'Entity', 'Loan');
        return !!loan && !!find(model, 'Entity', 'Loan item', loan);
      } },
      { task: 'Give Loan the relationships Borrower and Items.', passes: has('Entity', 'Loan', 'Relationship', 'Borrower', 'Items') },
    ],
  },
  {
    title: 'Your own model',
    guidePage: '7-your-own-model',
    question: 'Can you do it with a different story?',
    explanation:
      'Use the same questions, in the same order. Use your own names: the checks look only at the parts of your model, not at its names. A check cannot tell you if the model has the correct meaning, so compare it with the sample answer at the end.',
    example: '',
    checks: [
      { task: 'Things: add two or more entities, and give each one a field.', passes: (model) => {
        const entities = ofKind(model, 'Entity');
        return entities.length > 1 && entities.every((entity) => children(model, 'Field', entity).length > 0);
      } },
      { task: 'Things: write the fixed list as an enumeration.', passes: (model) => ofKind(model, 'Enumeration').length > 0 },
      { task: 'Steps: give one entity a lifecycle with two or more stages.', passes: (model) =>
        ofKind(model, 'Lifecycle').some((lifecycle) => children(model, 'LifecycleStage', lifecycle).length > 1) },
      { task: 'Actions: move it to each stage with a behaviour.', passes: reachesEachStage },
      { task: 'Endings: give one action two or more outcomes.', passes: (model) =>
        ofKind(model, 'Behaviour').some((behaviour) => children(model, 'Outcome', behaviour).length > 1) },
      { task: 'Conditions: make an action require a rule, and use each fact in a rule.', passes: (model) =>
        requiresRule(model) && noHint(model, 'hint.fact.unused') },
      { task: 'Ownership: connect the things, and give one of them an owner.', passes: (model) =>
        ofKind(model, 'Relationship').length > 0 && ofKind(model, 'Entity').some((entity) => !!entity.ownerId) },
    ],
  },
];

export const OWN_MODEL_STEP = TUTORIAL_STEPS.length - 1;

// Steps 1 to 6 continue with one model. Step 7 starts a new one.
export function startDocument(step: number): WorkspaceDocumentDto {
  return step === OWN_MODEL_STEP
    ? { path: 'model/bicycle-shop.modeller', content: 'rml 1.0\n\ncontext Bicycle shop\n  version 1.0.0\nend\n' }
    : { path: 'model/library.modeller', content: 'rml 1.0\n\ncontext Library\n  version 1.0.0\nend\n' };
}

export async function fetchAnswer(step: number): Promise<WorkspaceDocumentDto> {
  const response = await fetch(`${process.env.NEXT_PUBLIC_STUDIO_BASE_PATH ?? ''}/tutorial/models.json`);
  if (!response.ok) throw new Error(`Could not load the answer (status ${response.status}).`);
  return ((await response.json()) as WorkspaceDocumentDto[])[step];
}
