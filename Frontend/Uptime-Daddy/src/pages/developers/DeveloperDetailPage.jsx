import { useLayoutEffect, useRef } from "react";
import { Link, Navigate, useParams } from "react-router-dom";
import { ArrowLeft, ArrowRight } from "lucide-react";
import { ContributionArt, ProfileSource } from "../../components/CreditsBanner";
import Daddy from "../../Daddy";
import { DEVELOPERS, getDeveloperBySlug, PLATFORM_PARTS } from "../../util/credits";
import PlatformParts from "./PlatformParts";
import "./style.css";

export default function DeveloperDetailPage() {
  const { slug } = useParams();
  const person = getDeveloperBySlug(slug);
  const title = useRef(null);
  useLayoutEffect(() => {
    if (!person) return;
    window.scrollTo({ top:0, behavior:"instant" });
    title.current?.focus({ preventScroll:true });
  }, [person]);

  if (!person) return <Navigate to="/developers" replace/>;
  const next = DEVELOPERS[(DEVELOPERS.indexOf(person) + 1) % DEVELOPERS.length];
  const parts = PLATFORM_PARTS.filter(part => person.partIds.includes(part.id));

  return <article className="developers-page" key={slug}>
    <nav className="developer-navigation" aria-label="Udviklerprofiler">
      <Link to={"/developers#profil-" + slug}><ArrowLeft aria-hidden="true"/>Tilbage til holdet</Link>
      <Link to={"/developers/" + next.slug}>Mød {next.name}<ArrowRight aria-hidden="true"/></Link>
    </nav>
    <header className="developer-profile">
      <ContributionArt person={person}/>
      <div>
        <h1 ref={title} tabIndex={-1}>{person.name}</h1>
        {person.aliases && <p className="developer-alias">Også kendt som {new Intl.ListFormat("da").format(person.aliases)}</p>}
        <p className="credits-role">{person.tagline}</p>
        <p>{person.shoutout}</p>
        <ProfileSource person={person}/>
      </div>
    </header>
    <div className="developer-note">
      <Daddy variant="coffee"/>
      <blockquote>{person.thanks}<cite>UptimeDaddy</cite></blockquote>
    </div>
    <section className="developer-work">
      <h2>{person.contributionTitle ?? "Arbejdet på H5"}</h2>
      <p className="credits-role">{person.roles.join(" · ")}</p>
      <ul>{person.contributions.map(note => <li key={note}>{note}</li>)}</ul>
    </section>
    <PlatformParts parts={parts}/>
  </article>;
}
