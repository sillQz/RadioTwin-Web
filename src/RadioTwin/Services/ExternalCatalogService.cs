using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class ExternalCatalogService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<List<CatalogSearchResult>> SearchMouserAsync(string query, string apiKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("Для Mouser требуется Search API key.");
        var uri = "https://api.mouser.com/api/v1/search/keyword?apiKey=" + Uri.EscapeDataString(apiKey.Trim());
        var body = JsonSerializer.Serialize(new { SearchByKeywordRequest = new { keyword=query, records=25, startingRecord=0, searchOptions="InStock", searchWithYourSignUpLanguage="" } });
        using var response = await _http.PostAsync(uri, new StringContent(body, Encoding.UTF8, "application/json"), cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Mouser API: {(int)response.StatusCode} {response.ReasonPhrase}\n{Trim(json)}");
        using var document = JsonDocument.Parse(json);
        if (!TryProperty(document.RootElement,"SearchResults",out var search)||!TryProperty(search,"Parts",out var parts)||parts.ValueKind!=JsonValueKind.Array) return [];
        return parts.EnumerateArray().Select(p=>new CatalogSearchResult
        {
            Provider="Mouser", Manufacturer=Value(p,"Manufacturer"), PartNumber=Value(p,"ManufacturerPartNumber"), Description=Value(p,"Description"),
            Category=Value(p,"Category"), DatasheetUrl=Value(p,"DataSheetUrl"), ProductUrl=Value(p,"ProductDetailUrl"), Availability=Value(p,"Availability"), Price=FirstPrice(p)
        }).ToList();
    }

    public async Task<List<CatalogSearchResult>> SearchDigiKeyAsync(string query, string clientId, string accessToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId)||string.IsNullOrWhiteSpace(accessToken)) throw new InvalidOperationException("Для DigiKey требуются Client ID и OAuth access token.");
        using var request = new HttpRequestMessage(HttpMethod.Post,"https://api.digikey.com/products/v4/search/keyword");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",accessToken.Trim());request.Headers.Add("X-DIGIKEY-Client-Id",clientId.Trim());request.Headers.Add("X-DIGIKEY-Locale-Site","US");request.Headers.Add("X-DIGIKEY-Locale-Language","en");request.Headers.Add("X-DIGIKEY-Locale-Currency","USD");
        request.Content=new StringContent(JsonSerializer.Serialize(new { Keywords=query,Limit=25,Offset=0 }),Encoding.UTF8,"application/json");
        using var response=await _http.SendAsync(request,cancellationToken);var json=await response.Content.ReadAsStringAsync(cancellationToken);
        if(!response.IsSuccessStatusCode)throw new HttpRequestException($"DigiKey API: {(int)response.StatusCode} {response.ReasonPhrase}\n{Trim(json)}");
        using var document=JsonDocument.Parse(json);if(!TryProperty(document.RootElement,"Products",out var products)||products.ValueKind!=JsonValueKind.Array)return [];
        return products.EnumerateArray().Select(p=>new CatalogSearchResult{Provider="DigiKey",Manufacturer=NestedValue(p,"Manufacturer","Name"),PartNumber=Value(p,"ManufacturerProductNumber"),Description=NestedValue(p,"Description","ProductDescription"),Category=NestedValue(p,"Category","Name"),DatasheetUrl=Value(p,"DatasheetUrl"),ProductUrl=Value(p,"ProductUrl"),Availability=Value(p,"QuantityAvailable"),Price=FirstDigiKeyPrice(p)}).ToList();
    }

    private static bool TryProperty(JsonElement element,string name,out JsonElement value){foreach(var p in element.EnumerateObject())if(p.Name.Equals(name,StringComparison.OrdinalIgnoreCase)){value=p.Value;return true;}value=default;return false;}
    private static string Value(JsonElement element,string name)=>TryProperty(element,name,out var value)?value.ToString():"";
    private static string NestedValue(JsonElement element,string parent,string child)=>TryProperty(element,parent,out var p)&&p.ValueKind==JsonValueKind.Object?Value(p,child):"";
    private static string FirstPrice(JsonElement p)=>TryProperty(p,"PriceBreaks",out var a)&&a.ValueKind==JsonValueKind.Array&&a.GetArrayLength()>0?Value(a[0],"Price"):"";
    private static string FirstDigiKeyPrice(JsonElement p)=>TryProperty(p,"StandardPricing",out var a)&&a.ValueKind==JsonValueKind.Array&&a.GetArrayLength()>0?Value(a[0],"UnitPrice"):"";
    private static string Trim(string value)=>value.Length>500?value[..500]+"…":value;
}
