namespace OpenWish.Shared.Products;

/// <summary>
/// Builds the "Add to OpenWish" bookmarklet. It runs on the store page in the person's own browser,
/// so it can read product details from stores that block OpenWish's server.
/// </summary>
public static class ProductBookmarklet
{
    public const string CapturePath = "add";

    /// <summary>
    /// Longest encoded query the bookmarklet sends. Servers and proxies commonly reject request lines over 8 KB,
    /// so lower-priority details are shortened or left out on pages with very long metadata.
    /// </summary>
    public const int MaxQueryLength = 6000;

    // A javascript: URL is one line, and browsers percent-decode it before running it,
    // so this script avoids line breaks, comments, '%', and '#'.
    private static readonly string _script =
        "(()=>{" +
        "const d=document,l=location;" +
        "if(!/^https?:$/.test(l.protocol)){alert('Open a product page, then use Add to OpenWish.');return}" +
        "const m=n=>{const e=d.querySelector('meta[property=\"'+n+'\"],meta[name=\"'+n+'\"],meta[itemprop=\"'+n+'\"]');return e&&e.content||''};" +
        "const t=i=>{const e=d.getElementById(i);return e?(e.textContent||'').trim():''};" +
        "let j=null;" +
        "const f=x=>{if(j||!x||typeof x!=='object')return;if(Array.isArray(x)){x.forEach(f);return}" +
        "const y=[].concat(x['@type']);if(y.includes('Product')||y.includes('ProductGroup')){j=x;return}f(x['@graph'])};" +
        "d.querySelectorAll('script[type=\"application/ld+json\"]').forEach(s=>{try{f(JSON.parse(s.textContent))}catch(e){}});" +
        "j=j||{};" +
        "const g=[].concat(j.image||[])[0],a=d.getElementById('landingImage'),c=d.querySelector('.a-price .a-offscreen');" +
        "const offer=(x,n,cur)=>{if(!x||n>4)return;if(Array.isArray(x)){for(const v of x){const p=offer(v,n+1,cur);if(p)return p}return}" +
        "const k=x.priceCurrency||cur;for(const v of [x.price,x.lowPrice,x.highPrice]){if(v!=null&&/[1-9]/.test(String(v)))return [v,k]}" +
        "return offer(x.priceSpecification,n+1,k)||offer(x.offers,n+1)};" +
        "const tag=k=>{const v=m(k+':amount');return v?[v,m(k+':currency')]:null};" +
        "const scope='[itemscope]',prop='[itemprop=priceCurrency]';" +
        "const micro=()=>{const p=d.querySelector('[itemprop=price],[itemprop=lowPrice]');if(!p)return;" +
        "const own=s=>s&&Array.from(s.querySelectorAll(prop)).find(e=>e.parentElement.closest(scope)===s);" +
        "const s=p.parentElement.closest(scope),o=s&&s.getAttribute('itemprop')==='priceSpecification'&&s.parentElement,e=own(s)||(o&&own(o.closest(scope)));" +
        "return [p.getAttribute('content')||p.getAttribute('value')||p.textContent,e&&(e.getAttribute('content')||e.getAttribute('value')||e.textContent)]};" +
        "const [price,currency]=offer(j.offers,0)||tag('product:price')||tag('og:price')||tag('product:sale_price')||(c?[c.textContent]:null)||micro()||[];" +
        "const p={url:l.href," +
        "title:j.name||m('og:title')||t('productTitle')||d.title," +
        "description:j.description||m('og:description')||m('description')," +
        "price,currency," +
        "image:(g&&(g.url||g))||m('og:image')||m('twitter:image')||(a?a.getAttribute('data-old-hires')||a.src:'')};" +
        "const q=new URLSearchParams(),b=" + MaxQueryLength + ";" +
        "for(const k of['url','title','price','currency','image','description']){if(k==='currency'&&!q.has('price'))continue;" +
        "let v=String(p[k]||'').trim().slice(0,k==='description'?600:2000);if(!v)continue;q.set(k,v);" +
        "while(String(q).length>b&&(k==='title'||k==='description')&&v.length>40){v=v.slice(0,v.length>>1).trim();q.set(k,v)}" +
        "if(String(q).length>b){q.delete(k);if(k==='currency')q.delete('price')}}" +
        "const u=__OPENWISH_APP__+'" + CapturePath + "?'+q;" +
        "if(!window.open(u,'_blank'))l.href=u" +
        "})()";

    /// <summary>Returns the bookmarklet address for an OpenWish site, such as https://wishes.example/.</summary>
    public static string Create(Uri appBaseUri)
    {
        ArgumentNullException.ThrowIfNull(appBaseUri);
        if (!appBaseUri.IsAbsoluteUri || (appBaseUri.Scheme != Uri.UriSchemeHttp && appBaseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The OpenWish address must be an absolute http or https URL.", nameof(appBaseUri));
        }

        var origin = appBaseUri.GetLeftPart(UriPartial.Path);
        if (!origin.EndsWith('/'))
        {
            origin += "/";
        }

        // Escape characters that would break out of the JavaScript string or be decoded by the browser.
        var appLiteral = "'" + origin
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal)
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace("#", "%23", StringComparison.Ordinal) + "'";
        return "javascript:" + _script.Replace("__OPENWISH_APP__", appLiteral, StringComparison.Ordinal);
    }
}