import { ChevronDown } from "lucide-react";

export default function PlatformParts({ parts }) {
  return <section className="developers-parts">
    <h2>Sådan hænger det sammen</h2>
    {parts.map(part => <details key={part.id}>
      <summary>
        <strong>{part.title}</strong>
        <span>{part.stack}</span>
        <ChevronDown aria-hidden="true"/>
      </summary>
      <p>{part.description}</p>
      <p>{part.reportNote}</p>
    </details>)}
  </section>;
}
