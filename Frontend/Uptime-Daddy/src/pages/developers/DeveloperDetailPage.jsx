import { useLayoutEffect, useRef } from "react";
import { Link, Navigate, useParams } from "react-router-dom";
import { ArrowLeft, ArrowRight, Heart } from "lucide-react";
import { ContributionArt, ProfileSource } from "../../components/CreditsBanner";
import Daddy from "../../Daddy";
import { DEVELOPERS, getDeveloperBySlug, PLATFORM_PARTS } from "../../util/credits";
import PlatformParts from "./PlatformParts";
import "./style.css";
import "./profile.css";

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
      <div className="developer-bio">
        <p className="dev-kicker">{person.tagline}</p>
        <div className="developer-name">
          <h1 ref={title} tabIndex={-1}>{person.name}</h1>
          {person.aliases && <small>Også kendt som {new Intl.ListFormat("da").format(person.aliases)}</small>}
        </div>
        <p>{person.shoutout}</p>
        <div className="developer-tools">
          <ProfileSource person={person}/>
          <ul>{person.roles.map(role => <li key={role}>{role}</li>)}</ul>
        </div>
      </div>
    </header>

    <div className="developer-story dev-section">
      <section className="developer-work">
        <div className="dev-heading"><h2>{person.contributionTitle ?? "Arbejdet på H5"}</h2></div>
        <ul>{person.contributions.map(note => <li key={note.title}>
          <h3>{note.title}</h3>
          <p>{note.text}</p>
        </li>)}</ul>
      </section>
      <aside className="developer-note">
        <Daddy variant="king"/>
        <blockquote>{person.thanks}
          <cite><Heart aria-hidden="true"/>UptimeDaddy</cite>
        </blockquote>
      </aside>
    </div>
    <PlatformParts parts={parts}/>
    <nav className="dev-section" aria-label="Mød resten af holdet">
      <div className="dev-heading"><h2>Mød resten af holdet</h2></div>
      <div className="developer-others">
        {DEVELOPERS.filter(other => other !== person).map(other =>
          <Link key={other.slug} to={"/developers/" + other.slug}>
            <ContributionArt person={other}/>
            <div><strong>{other.name}</strong><small>{other.tagline}</small></div>
            <ArrowRight aria-hidden="true"/>
          </Link>)}
      </div>
    </nav>
  </article>;
}
