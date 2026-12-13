import { Activity, BellRing, ChevronDown, Database, GraduationCap, Monitor, Network } from "lucide-react";

const symbols = { frontend:Monitor, api:Database, worker:Activity, service:BellRing, infra:Network };

export default function PlatformParts({ parts }) {
  return <section className="developers-parts dev-section" aria-labelledby="parts-title">
    <div className="dev-heading"><h2 id="parts-title">Sådan hænger det sammen</h2></div>
    <div className="part-list">
      {parts.map(part => {
        const Icon = symbols[part.id];
        return <details key={part.id} className="part">
          <summary>
            <span className="part-icon" data-part={part.id}><Icon aria-hidden="true"/></span>
            <strong>{part.title}</strong>
            <span className="part-stack">{part.stack}</span>
            <ChevronDown className="part-expand" aria-hidden="true"/>
          </summary>
          <div className="part-body">
            <div><h3>På platformen i dag</h3><p>{part.description}</p></div>
            <div><h3><GraduationCap aria-hidden="true"/>I H5-projektet</h3><p>{part.reportNote}</p></div>
          </div>
        </details>;
      })}
    </div>
  </section>;
}
